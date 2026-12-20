using MistSiteMonitor.Core.Api;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Models;
using MistSiteMonitor.Core.Status;

namespace MistSiteMonitor.Core.Polling;

public enum RefreshOutcomeKind { Success, Failed, RateLimited, Skipped, NotConfigured }

public sealed record RefreshOutcome(RefreshOutcomeKind Kind, TimeSpan? RetryAfter = null, string? Error = null)
{
    public static readonly RefreshOutcome Success = new(RefreshOutcomeKind.Success);
    public static readonly RefreshOutcome Skipped = new(RefreshOutcomeKind.Skipped);
}

/// <summary>Everything the dashboard needs to draw itself.</summary>
public sealed record DashboardSnapshot(
    IReadOnlyList<MonitorSlot> Slots,
    OverallStatus Overall,
    ConnectionState Connection,
    DateTimeOffset GeneratedAt);

/// <summary>
/// Fetches status for the selected monitors and keeps the last known good data.
/// - Only one refresh runs at a time; overlapping calls return <see cref="RefreshOutcome.Skipped"/>.
/// - On failure, the last known statuses are kept (a confirmed DOWN stays visible).
/// - Response times use a separate, slower schedule to stay within UptimeRobot's rate limit.
/// Events may fire on a background thread; UI code must marshal to its own thread.
/// </summary>
public sealed class MonitorService
{
    public const int MaxSelectedMonitors = 3;
    private const string Category = "Monitor";

    private readonly Func<IUptimeRobotClient?> _clientFactory;
    private readonly IAppLogger _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly RequestBudget _budget;
    private readonly TimeSpan _responseTimeRefresh;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _state = new();
    private readonly TransitionTracker _tracker = new();

    private readonly Dictionary<long, MonitorInfo> _lastInfo = new();
    private readonly Dictionary<long, DateTimeOffset> _lastUpdated = new();
    private readonly Dictionary<long, (double? Value, DateTimeOffset FetchedAt)> _responseTimes = new();
    private IReadOnlyList<long> _selected = Array.Empty<long>();
    private ConnectionState _connection = ConnectionState.NotStarted;

    public MonitorService(Func<IUptimeRobotClient?> clientFactory, IAppLogger? log = null,
        Func<DateTimeOffset>? now = null, RequestBudget? budget = null, TimeSpan? responseTimeRefresh = null)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _log = log ?? NullLogger.Instance;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _budget = budget ?? new RequestBudget(now: _now);
        _responseTimeRefresh = responseTimeRefresh ?? TimeSpan.FromMinutes(5);
        Current = BuildSnapshotLocked();
    }

    public DashboardSnapshot Current { get; private set; }

    public event Action<DashboardSnapshot>? SnapshotChanged;
    public event Action<StatusTransition>? TransitionDetected;

    public IReadOnlyList<long> SelectedMonitorIds
    {
        get { lock (_state) return _selected; }
    }

    public void SetSelection(IEnumerable<long> monitorIds)
    {
        var ids = NormalizeSelection(monitorIds);
        DashboardSnapshot snapshot;
        lock (_state)
        {
            if (_selected.SequenceEqual(ids)) return;
            _selected = ids;
            _tracker.Retain(ids);
            snapshot = Current = BuildSnapshotLocked();
        }
        SnapshotChanged?.Invoke(snapshot);
    }

    public static IReadOnlyList<long> NormalizeSelection(IEnumerable<long> monitorIds) =>
        (monitorIds ?? Array.Empty<long>()).Where(id => id > 0).Distinct().Take(MaxSelectedMonitors).ToArray();

    /// <summary>Clears the connection error (e.g. after the API key is removed or replaced).</summary>
    public void ResetConnection(string? reason = null)
    {
        DashboardSnapshot snapshot;
        lock (_state)
        {
            _connection = new ConnectionState(false, reason, _connection.LastSuccess);
            snapshot = Current = BuildSnapshotLocked();
        }
        SnapshotChanged?.Invoke(snapshot);
    }

    public async Task<RefreshOutcome> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!await _refreshGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return RefreshOutcome.Skipped;

        IReadOnlyList<StatusTransition> transitions = Array.Empty<StatusTransition>();
        try
        {
            var ids = SelectedMonitorIds;
            if (ids.Count == 0)
            {
                Publish();
                return new RefreshOutcome(RefreshOutcomeKind.NotConfigured, Error: "No monitors selected.");
            }

            var client = _clientFactory();
            if (client is null)
            {
                MarkFailure("No UptimeRobot API key is saved. Open Settings to add one.");
                return new RefreshOutcome(RefreshOutcomeKind.NotConfigured, Error: "No API key.");
            }

            if (_budget.BlockedFor() is { } blocked)
            {
                return new RefreshOutcome(RefreshOutcomeKind.RateLimited, blocked, "Waiting for UptimeRobot's rate limit to reset.");
            }

            if (!_budget.TryAcquire())
            {
                return new RefreshOutcome(RefreshOutcomeKind.RateLimited, TimeSpan.FromSeconds(30),
                    "Pausing briefly to stay within UptimeRobot's request limit.");
            }

            IReadOnlyList<MonitorInfo> all;
            try
            {
                all = await client.GetMonitorsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (UptimeRobotRateLimitException ex)
            {
                _budget.BlockUntil(_now() + ex.RetryAfter);
                MarkFailure(ex.Message);
                _log.Warn(Category, $"Rate limited; waiting {ex.RetryAfter.TotalSeconds:0}s.");
                return new RefreshOutcome(RefreshOutcomeKind.RateLimited, ex.RetryAfter, ex.Message);
            }
            catch (UptimeRobotException ex)
            {
                MarkFailure(ex.Message);
                _log.Warn(Category, "Refresh failed: " + ex.Message, ex);
                return new RefreshOutcome(RefreshOutcomeKind.Failed, Error: ex.Message);
            }

            var now = _now();
            var byId = new Dictionary<long, MonitorInfo>();
            foreach (var m in all) byId.TryAdd(m.Id, m);

            lock (_state)
            {
                foreach (var id in ids)
                {
                    if (byId.TryGetValue(id, out var info))
                    {
                        _lastInfo[id] = info;
                        _lastUpdated[id] = now;
                    }
                    else
                    {
                        // Confirmed absent from the account (deleted?), not a connection problem.
                        _lastInfo.Remove(id);
                        _lastUpdated[id] = now;
                    }
                }
                _connection = new ConnectionState(true, null, now);
            }

            transitions = _tracker.Update(ids.Where(byId.ContainsKey).Select(id => byId[id]));
            await RefreshResponseTimesAsync(client, ids, byId, cancellationToken).ConfigureAwait(false);
            Publish();
            return RefreshOutcome.Success;
        }
        finally
        {
            _refreshGate.Release();
            foreach (var t in transitions)
            {
                _log.Info(Category, $"Transition: {t.DisplayHost} {t.Kind}");
                TransitionDetected?.Invoke(t);
            }
        }
    }

    private async Task RefreshResponseTimesAsync(IUptimeRobotClient client, IReadOnlyList<long> ids,
        IReadOnlyDictionary<long, MonitorInfo> byId, CancellationToken cancellationToken)
    {
        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var info)) continue;
            if (string.Equals(info.Type, "HEARTBEAT", StringComparison.OrdinalIgnoreCase)) continue;

            var now = _now();
            (double? Value, DateTimeOffset FetchedAt) previous;
            bool hasPrevious;
            lock (_state) hasPrevious = _responseTimes.TryGetValue(id, out previous);
            if (hasPrevious && now - previous.FetchedAt < _responseTimeRefresh) continue;

            // Keep two request slots free so the next status poll is never starved.
            if (!_budget.TryAcquire(reserve: 2)) break;

            try
            {
                var value = await client.GetLatestResponseTimeMsAsync(id, cancellationToken).ConfigureAwait(false);
                lock (_state) _responseTimes[id] = (value, now);
            }
            catch (UptimeRobotRateLimitException ex)
            {
                _budget.BlockUntil(now + ex.RetryAfter);
                break;
            }
            catch (UptimeRobotException ex)
            {
                // Response time is a nice-to-have; keep the old value and retry on the slow schedule.
                _log.Warn(Category, $"Response time unavailable for monitor {id}: {ex.Message}");
                lock (_state) _responseTimes[id] = (hasPrevious ? previous.Value : null, now);
            }
        }
    }

    private void MarkFailure(string message)
    {
        lock (_state) _connection = new ConnectionState(false, message, _connection.LastSuccess);
        Publish();
    }

    private void Publish()
    {
        DashboardSnapshot snapshot;
        lock (_state) snapshot = Current = BuildSnapshotLocked();
        SnapshotChanged?.Invoke(snapshot);
    }

    private DashboardSnapshot BuildSnapshotLocked()
    {
        var slots = _selected.Select(id => new MonitorSlot(
            id,
            _lastInfo.GetValueOrDefault(id),
            _responseTimes.TryGetValue(id, out var rt) ? rt.Value : null,
            _lastUpdated.TryGetValue(id, out var at) ? at : null)).ToArray();
        return new DashboardSnapshot(slots, StatusEvaluator.Evaluate(slots, _connection), _connection, _now());
    }
}
