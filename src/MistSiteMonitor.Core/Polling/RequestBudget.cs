namespace MistSiteMonitor.Core.Polling;

/// <summary>
/// Client-side rate limiter (sliding window). UptimeRobot's free plan allows
/// 10 requests per minute; the app stays under 8 to leave headroom.
/// After a 429 the budget is blocked until UptimeRobot's Retry-After time.
/// </summary>
public sealed class RequestBudget
{
    public const int DefaultMaxPerMinute = 8;

    private readonly int _max;
    private readonly TimeSpan _window;
    private readonly Func<DateTimeOffset> _now;
    private readonly Queue<DateTimeOffset> _stamps = new();
    private readonly object _gate = new();
    private DateTimeOffset? _blockedUntil;

    public RequestBudget(int maxPerWindow = DefaultMaxPerMinute, TimeSpan? window = null, Func<DateTimeOffset>? now = null)
    {
        if (maxPerWindow < 1) throw new ArgumentOutOfRangeException(nameof(maxPerWindow));
        _max = maxPerWindow;
        _window = window ?? TimeSpan.FromMinutes(1);
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Takes one request slot, leaving at least <paramref name="reserve"/> slots unused.</summary>
    public bool TryAcquire(int reserve = 0)
    {
        lock (_gate)
        {
            var now = _now();
            if (_blockedUntil is { } until && now < until) return false;
            Trim(now);
            if (_stamps.Count + 1 > _max - reserve) return false;
            _stamps.Enqueue(now);
            return true;
        }
    }

    public void BlockUntil(DateTimeOffset until)
    {
        lock (_gate)
        {
            if (_blockedUntil is null || until > _blockedUntil) _blockedUntil = until;
        }
    }

    /// <summary>How long until requests are allowed again after a 429, or null.</summary>
    public TimeSpan? BlockedFor()
    {
        lock (_gate)
        {
            var now = _now();
            return _blockedUntil is { } until && now < until ? until - now : null;
        }
    }

    public int Remaining
    {
        get
        {
            lock (_gate)
            {
                Trim(_now());
                return Math.Max(0, _max - _stamps.Count);
            }
        }
    }

    private void Trim(DateTimeOffset now)
    {
        while (_stamps.Count > 0 && now - _stamps.Peek() >= _window) _stamps.Dequeue();
    }
}
