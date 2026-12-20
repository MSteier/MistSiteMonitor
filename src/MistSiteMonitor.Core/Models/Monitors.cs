namespace MistSiteMonitor.Core.Models;

/// <summary>
/// Monitor states as defined by the UptimeRobot v3 API
/// (allowed values: PAUSED, STARTED, UP, LOOKS_DOWN, DOWN).
/// Anything else maps to <see cref="Unknown"/>.
/// </summary>
public enum MonitorStatus
{
    Unknown,
    Up,
    Down,
    /// <summary>UptimeRobot saw a failure and is re-checking before confirming DOWN.</summary>
    LooksDown,
    Paused,
    /// <summary>Monitor was created/started but has not been checked yet.</summary>
    Started,
}

public static class MonitorStatusParser
{
    public static MonitorStatus Parse(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "UP" => MonitorStatus.Up,
        "DOWN" => MonitorStatus.Down,
        "LOOKS_DOWN" or "LOOKSDOWN" or "SEEMS_DOWN" => MonitorStatus.LooksDown,
        "PAUSED" => MonitorStatus.Paused,
        "STARTED" or "NOT_CHECKED_YET" => MonitorStatus.Started,
        _ => MonitorStatus.Unknown,
    };

    /// <summary>Legacy numeric codes (v2 API), accepted defensively.</summary>
    public static MonitorStatus ParseLegacyCode(long code) => code switch
    {
        0 => MonitorStatus.Paused,
        1 => MonitorStatus.Started,
        2 => MonitorStatus.Up,
        8 => MonitorStatus.LooksDown,
        9 => MonitorStatus.Down,
        _ => MonitorStatus.Unknown,
    };

    public static string ToLabel(MonitorStatus status) => status switch
    {
        MonitorStatus.Up => "ONLINE",
        MonitorStatus.Down => "DOWN",
        MonitorStatus.LooksDown => "VERIFYING",
        MonitorStatus.Paused => "PAUSED",
        MonitorStatus.Started => "PENDING",
        _ => "UNKNOWN",
    };
}

/// <summary>One monitor as returned by GET /v3/monitors (only the fields this app needs).</summary>
public sealed record MonitorInfo(
    long Id,
    string FriendlyName,
    string? Url,
    string? Type,
    MonitorStatus Status,
    string RawStatus,
    double? CurrentStateDurationSeconds)
{
    /// <summary>Short form of the URL for notifications, e.g. "search.misttechnologies.net".</summary>
    public string DisplayHost =>
        Url is not null && Uri.TryCreate(Url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host)
            ? u.Host
            : FriendlyName;
}
