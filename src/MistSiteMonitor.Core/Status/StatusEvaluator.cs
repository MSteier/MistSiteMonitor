using System.Globalization;
using MistSiteMonitor.Core.Models;

namespace MistSiteMonitor.Core.Status;

/// <summary>The overall indicator colour.</summary>
public enum OverallHealth
{
    /// <summary>GREEN: every selected monitor is UP and data is current.</summary>
    Operational,
    /// <summary>RED: at least one selected monitor is confirmed DOWN.</summary>
    Outage,
    /// <summary>AMBER: no confirmed outage, but status is uncertain (connection problem, paused, verifying, ...).</summary>
    Unknown,
}

/// <summary>One of the (up to three) dashboard slots.</summary>
public sealed record MonitorSlot(long MonitorId, MonitorInfo? Info, double? ResponseTimeMs, DateTimeOffset? LastUpdated)
{
    public MonitorStatus Status => Info?.Status ?? MonitorStatus.Unknown;
    public string DisplayName => Info?.FriendlyName ?? $"Monitor #{MonitorId}";
    public bool IsMissing => Info is null;
}

/// <summary>Result of the last attempts to contact UptimeRobot.</summary>
public sealed record ConnectionState(bool LastRefreshSucceeded, string? Error, DateTimeOffset? LastSuccess)
{
    public static readonly ConnectionState NotStarted = new(false, null, null);
    public bool HasEverSucceeded => LastSuccess is not null;
}

public sealed record OverallStatus(
    OverallHealth Health,
    string Headline,
    string Detail,
    IReadOnlyList<MonitorSlot> DownSlots,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Pure rules for the main indicator. Order of precedence:
/// 1. Any confirmed DOWN (even from the last known data during a connection failure) → RED.
/// 2. Connection failure → AMBER (never a false outage).
/// 3. Any monitor not UP (paused, verifying, not checked yet, unknown, missing) → AMBER.
/// 4. Otherwise → GREEN.
/// </summary>
public static class StatusEvaluator
{
    public const string OperationalHeadline = "ALL SYSTEMS OPERATIONAL";
    public const string OutageHeadline = "SYSTEM OUTAGE DETECTED";
    public const string ConnectionHeadline = "CONNECTION PROBLEM";
    public const string AttentionHeadline = "STATUS UNCERTAIN";
    public const string NotConfiguredHeadline = "NO WEBSITES SELECTED";

    public static OverallStatus Evaluate(IReadOnlyList<MonitorSlot> slots, ConnectionState connection)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(connection);

        if (slots.Count == 0)
        {
            return new OverallStatus(OverallHealth.Unknown, NotConfiguredHeadline,
                "Open Settings to choose the websites you want to watch.",
                Array.Empty<MonitorSlot>(), Array.Empty<string>());
        }

        var warnings = new List<string>();

        if (!connection.LastRefreshSucceeded)
        {
            var reason = string.IsNullOrWhiteSpace(connection.Error) ? "Waiting for the first update." : connection.Error!;
            warnings.Add(connection.LastSuccess is { } last
                ? $"{reason} Showing the last status received at {last.ToLocalTime().ToString("h:mm:ss tt", CultureInfo.InvariantCulture)}."
                : reason);
        }

        foreach (var slot in slots)
        {
            var warning = SlotWarning(slot, connection);
            if (warning is not null) warnings.Add(warning);
        }

        var down = slots.Where(s => s.Status == MonitorStatus.Down).ToList();
        if (down.Count > 0)
        {
            var detail = down.Count == 1
                ? $"1 of {slots.Count} monitored websites is down."
                : $"{down.Count} of {slots.Count} monitored websites are down.";
            return new OverallStatus(OverallHealth.Outage, OutageHeadline, detail, down, warnings);
        }

        if (!connection.LastRefreshSucceeded)
        {
            return new OverallStatus(OverallHealth.Unknown, ConnectionHeadline,
                "Current status could not be retrieved from UptimeRobot. No outage has been confirmed.",
                down, warnings);
        }

        if (slots.Any(s => s.Status != MonitorStatus.Up))
        {
            return new OverallStatus(OverallHealth.Unknown, AttentionHeadline,
                "No outage is confirmed, but not every website is reporting ONLINE. See the notes below.",
                down, warnings);
        }

        return new OverallStatus(OverallHealth.Operational, OperationalHeadline, AllOnlineText(slots.Count),
            down, warnings);
    }

    public static string AllOnlineText(int count) => count switch
    {
        1 => "The monitored website is online.",
        2 => "Both monitored websites are online.",
        3 => "All three monitored websites are online.",
        _ => $"All {count} monitored websites are online.",
    };

    private static string? SlotWarning(MonitorSlot slot, ConnectionState connection)
    {
        if (slot.IsMissing)
        {
            // Before the first successful update, "missing" just means "no data yet".
            return connection.HasEverSucceeded
                ? $"Monitor #{slot.MonitorId} was not found in your UptimeRobot account. Choose another in Settings."
                : null;
        }

        return slot.Status switch
        {
            MonitorStatus.Up or MonitorStatus.Down => null,
            MonitorStatus.LooksDown => $"{slot.DisplayName} may be down. UptimeRobot is re-checking before confirming.",
            MonitorStatus.Paused => $"{slot.DisplayName} is paused in UptimeRobot, so it is not being checked.",
            MonitorStatus.Started => $"{slot.DisplayName} has not been checked by UptimeRobot yet.",
            _ => $"{slot.DisplayName} reported an unrecognised status ('{slot.Info!.RawStatus}').",
        };
    }
}
