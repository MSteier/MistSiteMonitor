using MistSiteMonitor.Core.Models;

namespace MistSiteMonitor.Core.Status;

public enum TransitionKind { WentDown, Recovered }

public sealed record StatusTransition(long MonitorId, string Name, string? Url, string DisplayHost, TransitionKind Kind);

/// <summary>
/// Remembers which monitors are in an outage so each outage produces exactly one
/// "DOWN" notification and one "RECOVERED" notification.
/// - A monitor enters an outage the first time it is seen as DOWN (including at startup).
/// - It leaves the outage only when it is seen as UP.
/// - In-between states (LOOKS_DOWN, PAUSED, ...) neither start nor end an outage.
/// </summary>
public sealed class TransitionTracker
{
    private readonly HashSet<long> _inOutage = new();
    private readonly object _gate = new();

    public IReadOnlyList<StatusTransition> Update(IEnumerable<MonitorInfo> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var transitions = new List<StatusTransition>();
        lock (_gate)
        {
            foreach (var m in current)
            {
                if (m.Status == MonitorStatus.Down && _inOutage.Add(m.Id))
                {
                    transitions.Add(new StatusTransition(m.Id, m.FriendlyName, m.Url, m.DisplayHost, TransitionKind.WentDown));
                }
                else if (m.Status == MonitorStatus.Up && _inOutage.Remove(m.Id))
                {
                    transitions.Add(new StatusTransition(m.Id, m.FriendlyName, m.Url, m.DisplayHost, TransitionKind.Recovered));
                }
            }
        }
        return transitions;
    }

    /// <summary>Forget monitors that are no longer selected.</summary>
    public void Retain(IEnumerable<long> monitorIds)
    {
        var keep = monitorIds.ToHashSet();
        lock (_gate) _inOutage.RemoveWhere(id => !keep.Contains(id));
    }

    public bool IsInOutage(long monitorId)
    {
        lock (_gate) return _inOutage.Contains(monitorId);
    }
}

/// <summary>Builds the Windows notification text for a transition.</summary>
public static class NotificationText
{
    public const string AlertTitle = "MIST TECHNOLOGIES ALERT";
    public const string RecoveredTitle = "MIST TECHNOLOGIES RECOVERED";

    public static (string Title, string Body) For(StatusTransition t) => t.Kind switch
    {
        TransitionKind.WentDown => (AlertTitle, $"Website DOWN:\n{t.DisplayHost}"),
        _ => (RecoveredTitle, $"Website ONLINE:\n{t.DisplayHost}"),
    };
}
