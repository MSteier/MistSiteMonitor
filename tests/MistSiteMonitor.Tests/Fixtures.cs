using System.Text.Json;
using MistSiteMonitor.Core.Models;
using MistSiteMonitor.Core.Status;

namespace MistSiteMonitor.Tests;

/// <summary>Sample API payloads shaped like UptimeRobot v3 (GET /monitors → { nextLink, data[] }).</summary>
public static class Fixtures
{
    public const long SearchId = 805097198;
    public const long SiteId = 805100001;
    public const long VodouId = 805100002;

    public static string MonitorJson(long id, string name, string? url, string status, string type = "HTTP") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = id,
            ["friendlyName"] = name,
            ["url"] = url,
            ["type"] = type,
            ["status"] = status,
            ["interval"] = 300,
            ["currentStateDuration"] = 3600,
            ["lastIncidentId"] = null,
            ["userId"] = 1234,
            ["tags"] = Array.Empty<object>(),
            ["createDateTime"] = "2026-12-19T22:00:00.000Z",
        });

    public static string MonitorList(string? nextLink, params string[] monitors) =>
        $"{{\"nextLink\":{(nextLink is null ? "null" : JsonSerializer.Serialize(nextLink))},\"data\":[{string.Join(",", monitors)}]}}";

    public static string ThreeMonitors(string s1 = "UP", string s2 = "UP", string s3 = "UP") => MonitorList(null,
        MonitorJson(SearchId, "Mist technologies SearXNG Search.", "https://search.misttechnologies.net/healthz", s1),
        MonitorJson(SiteId, "Mist Technologies Website", "https://misttechnologies.net", s2),
        MonitorJson(VodouId, "Vodou Download", "https://vodou.misttechnologies.net", s3));

    public static MonitorInfo Info(long id, MonitorStatus status, string name = "Site", string? url = null) =>
        new(id, name, url ?? $"https://site{id}.example.com", "HTTP", status, status.ToString().ToUpperInvariant(), 60);

    public static MonitorSlot Slot(long id, MonitorStatus? status) =>
        new(id, status is null ? null : Info(id, status.Value, $"Site {id}"), 120, DateTimeOffset.UtcNow);

    public static readonly ConnectionState Connected = new(true, null, DateTimeOffset.UtcNow);
    public static readonly ConnectionState Disconnected = new(false, "Could not reach UptimeRobot.", DateTimeOffset.UtcNow.AddMinutes(-3));
    public static readonly ConnectionState NeverConnected = new(false, "Could not reach UptimeRobot.", null);
}
