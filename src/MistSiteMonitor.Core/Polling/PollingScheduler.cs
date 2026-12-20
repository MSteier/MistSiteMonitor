using MistSiteMonitor.Core.Logging;

namespace MistSiteMonitor.Core.Polling;

/// <summary>When to poll next, given what just happened.</summary>
public static class BackoffPolicy
{
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Returns the delay before the next refresh, or null to wait for a manual trigger.
    /// - Success: the configured interval (null in manual mode).
    /// - Failure: 30s, 60s, 2m, 4m, then every 5m. This also applies in manual mode,
    ///   so the app keeps trying to reconnect after a startup failure.
    /// - Rate limited: UptimeRobot's Retry-After, never shorter than the interval.
    /// </summary>
    public static TimeSpan? NextDelay(TimeSpan? interval, RefreshOutcome outcome, int consecutiveFailures)
    {
        switch (outcome.Kind)
        {
            case RefreshOutcomeKind.Failed:
            {
                var n = Math.Clamp(consecutiveFailures, 1, 10);
                var delay = TimeSpan.FromTicks(FirstRetry.Ticks * (1L << (n - 1)));
                return delay > MaxRetry ? MaxRetry : delay;
            }
            case RefreshOutcomeKind.RateLimited:
            {
                var wait = outcome.RetryAfter ?? TimeSpan.FromSeconds(60);
                if (interval is { } i && i > wait) wait = i;
                return wait > MaxRateLimitWait ? MaxRateLimitWait : wait;
            }
            case RefreshOutcomeKind.NotConfigured:
                return null; // wait until settings change and trigger a refresh
            default:
                return interval;
        }
    }
}

/// <summary>
/// Runs refreshes on a background loop. Exactly one refresh can run at a time:
/// "Refresh Now" wakes the loop rather than starting a second request.
/// </summary>
public sealed class PollingScheduler : IAsyncDisposable
{
    private const string Category = "Polling";

    private readonly Func<CancellationToken, Task<RefreshOutcome>> _refresh;
    private readonly IAppLogger _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();

    private TimeSpan? _interval;
    private CancellationTokenSource? _wake;
    private bool _pendingTrigger;
    private Task? _loop;
    private int _consecutiveFailures;

    public PollingScheduler(Func<CancellationToken, Task<RefreshOutcome>> refresh, TimeSpan? interval,
        IAppLogger? log = null, Func<DateTimeOffset>? now = null)
    {
        _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
        _interval = interval;
        _log = log ?? NullLogger.Instance;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Raised when refreshing starts/stops or the next run time changes (background thread).</summary>
    public event Action? StateChanged;

    public bool IsRefreshing { get; private set; }
    public DateTimeOffset? NextRefreshAt { get; private set; }
    public RefreshOutcome? LastOutcome { get; private set; }

    /// <summary>Polling interval; null means manual refresh only.</summary>
    public TimeSpan? Interval
    {
        get { lock (_gate) return _interval; }
        set
        {
            lock (_gate) _interval = value;
            TriggerNow();
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is not null) return;
            _loop = Task.Run(() => LoopAsync(_stop.Token));
        }
    }

    /// <summary>Run a refresh as soon as possible (coalesces with one already running).</summary>
    public void TriggerNow()
    {
        lock (_gate)
        {
            if (_wake is not null) _wake.Cancel();
            else _pendingTrigger = true;
        }
    }

    public async Task StopAsync()
    {
        Task? loop;
        lock (_gate) loop = _loop;
        if (!_stop.IsCancellationRequested) _stop.Cancel();
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task LoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            IsRefreshing = true;
            NextRefreshAt = null;
            Raise();

            RefreshOutcome outcome;
            try
            {
                outcome = await _refresh(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error(Category, "Unexpected error during refresh.", ex);
                outcome = new RefreshOutcome(RefreshOutcomeKind.Failed, Error: ex.Message);
            }

            if (outcome.Kind is RefreshOutcomeKind.Failed or RefreshOutcomeKind.RateLimited) _consecutiveFailures++;
            else if (outcome.Kind != RefreshOutcomeKind.Skipped) _consecutiveFailures = 0;

            var delay = BackoffPolicy.NextDelay(Interval, outcome, _consecutiveFailures);
            LastOutcome = outcome;
            IsRefreshing = false;
            NextRefreshAt = delay is { } d ? _now() + d : null;
            Raise();

            await WaitAsync(delay, stop).ConfigureAwait(false);
        }
    }

    private async Task WaitAsync(TimeSpan? delay, CancellationToken stop)
    {
        CancellationTokenSource wake;
        lock (_gate)
        {
            if (_pendingTrigger)
            {
                _pendingTrigger = false;
                return;
            }
            wake = _wake = CancellationTokenSource.CreateLinkedTokenSource(stop);
        }

        try
        {
            await Task.Delay(delay ?? Timeout.InfiniteTimeSpan, wake.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // woken by TriggerNow, an interval change, or shutdown
        }
        finally
        {
            lock (_gate)
            {
                _wake = null;
                _pendingTrigger = false;
            }
            wake.Dispose();
        }
    }

    private void Raise()
    {
        try { StateChanged?.Invoke(); }
        catch (Exception ex) { _log.Warn(Category, "StateChanged handler failed.", ex); }
    }
}
