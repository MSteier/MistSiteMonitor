using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Models;

namespace MistSiteMonitor.Core.Api;

/// <summary>Read-only access to an UptimeRobot account.</summary>
public interface IUptimeRobotClient
{
    /// <summary>GET /v3/monitors, following every page.</summary>
    Task<IReadOnlyList<MonitorInfo>> GetMonitorsAsync(CancellationToken cancellationToken = default);

    /// <summary>Most recent response time in milliseconds, or null when UptimeRobot has none.</summary>
    Task<double?> GetLatestResponseTimeMsAsync(long monitorId, CancellationToken cancellationToken = default);
}

/// <summary>
/// UptimeRobot API v3 client.
/// - Authenticates with "Authorization: Bearer &lt;key&gt;".
/// - Only issues GET requests: it can never create, edit, pause or delete monitors.
/// - Only talks HTTPS to api.uptimerobot.com; the key is never sent anywhere else,
///   even if a pagination link points elsewhere.
/// - Uses the platform's normal certificate validation (never overridden).
/// </summary>
public sealed class UptimeRobotClient : IUptimeRobotClient
{
    public const string BaseUrl = "https://api.uptimerobot.com/v3/";
    public const string ApiHost = "api.uptimerobot.com";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private const int MaxPages = 50;
    private const string Category = "Api";

    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly IAppLogger _log;
    private readonly TimeSpan _timeout;
    private readonly Func<DateTimeOffset> _now;

    public UptimeRobotClient(HttpClient http, string apiKey, IAppLogger? log = null,
        TimeSpan? timeout = null, Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("An API key is required.", nameof(apiKey));
        _http = http;
        _apiKey = apiKey.Trim();
        _log = log ?? NullLogger.Instance;
        _timeout = timeout ?? DefaultTimeout;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<MonitorInfo>> GetMonitorsAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<MonitorInfo>();
        var seen = new HashSet<long>();
        Uri? next = new(BaseUrl + "monitors?limit=200");
        var visited = new HashSet<string>(StringComparer.Ordinal);

        for (var page = 0; next is not null; page++)
        {
            if (page >= MaxPages)
            {
                _log.Warn(Category, $"Stopped after {MaxPages} pages of monitors.");
                break;
            }
            if (!visited.Add(next.AbsoluteUri)) break; // pagination loop guard

            using var doc = await GetJsonAsync(next, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array)
            {
                throw new UptimeRobotResponseException("UptimeRobot's monitor list was not in the expected format.");
            }

            foreach (var item in data.EnumerateArray())
            {
                var monitor = MonitorJson.Parse(item);
                if (monitor is not null && seen.Add(monitor.Id)) results.Add(monitor);
            }

            next = ResolveNextLink(root);
        }

        _log.Info(Category, $"Retrieved {results.Count} monitor(s).");
        return results;
    }

    public async Task<double?> GetLatestResponseTimeMsAsync(long monitorId, CancellationToken cancellationToken = default)
    {
        var to = _now().ToUniversalTime();
        var from = to.AddHours(-3);
        var uri = new Uri(string.Create(CultureInfo.InvariantCulture,
            $"{BaseUrl}monitors/{monitorId}/stats/response-time?from={Iso(from)}&to={Iso(to)}&includeTimeSeries=true"));

        using var doc = await GetJsonAsync(uri, cancellationToken).ConfigureAwait(false);
        return ParseLatestResponseTime(doc.RootElement);
    }

    // ---------------------------------------------------------------- helpers

    private static string Iso(DateTimeOffset t) =>
        Uri.EscapeDataString(t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

    internal static double? ParseLatestResponseTime(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (root.TryGetProperty("time_series", out var series) && series.ValueKind == JsonValueKind.Array)
        {
            DateTimeOffset? latestAt = null;
            double? latest = null;
            foreach (var point in series.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Object) continue;
                if (!point.TryGetProperty("value", out var v) || v.ValueKind != JsonValueKind.Number) continue;
                if (!point.TryGetProperty("timestamp", out var ts) || ts.ValueKind != JsonValueKind.String) continue;
                if (!DateTimeOffset.TryParse(ts.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var at)) continue;
                if (latestAt is null || at > latestAt)
                {
                    latestAt = at;
                    latest = v.GetDouble();
                }
            }
            if (latest is not null) return latest;
        }

        if (root.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.Object &&
            summary.TryGetProperty("avg", out var avg) && avg.ValueKind == JsonValueKind.Number)
        {
            return avg.GetDouble();
        }

        return null;
    }

    /// <summary>
    /// Follows "nextLink" only if it is HTTPS on api.uptimerobot.com, because the
    /// API key travels with the request.
    /// </summary>
    internal static Uri? ResolveNextLink(JsonElement root)
    {
        if (!root.TryGetProperty("nextLink", out var link) || link.ValueKind != JsonValueKind.String) return null;
        var text = link.GetString();
        if (string.IsNullOrWhiteSpace(text)) return null;

        Uri? uri = null;
        if (Uri.TryCreate(text, UriKind.Absolute, out var abs) &&
            (abs.Scheme == Uri.UriSchemeHttps || abs.Scheme == Uri.UriSchemeHttp))
        {
            uri = abs;
        }
        else if (Uri.TryCreate(new Uri(BaseUrl), text, out var rel))
        {
            uri = rel;
        }

        if (uri is null) return null;
        if (uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!string.Equals(uri.Host, ApiHost, StringComparison.OrdinalIgnoreCase)) return null;
        return uri;
    }

    private async Task<JsonDocument> GetJsonAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, ApiHost, StringComparison.OrdinalIgnoreCase))
            throw new UptimeRobotException("Refusing to send the API key to a non-UptimeRobot or non-HTTPS address.");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("MistSiteMonitor/1.0");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UptimeRobotTimeoutException(
                $"UptimeRobot did not respond within {_timeout.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new UptimeRobotUnavailableException("Could not reach UptimeRobot. Check your internet connection.", ex);
        }

        using (response)
        {
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new UptimeRobotTimeoutException(
                    $"UptimeRobot did not finish responding within {_timeout.TotalSeconds:0} seconds.");
            }
            catch (HttpRequestException ex)
            {
                throw new UptimeRobotUnavailableException("The connection to UptimeRobot was interrupted.", ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                var error = MapError(response, body, _now());
                _log.Warn(Category, $"GET {uri.AbsolutePath} failed: HTTP {(int)response.StatusCode} {error.ErrorCode}");
                throw error;
            }

            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException ex)
            {
                throw new UptimeRobotResponseException("UptimeRobot returned data that could not be read.", ex);
            }
        }
    }

    internal static UptimeRobotException MapError(HttpResponseMessage response, string body, DateTimeOffset now)
    {
        var status = (int)response.StatusCode;
        var (code, message) = ParseErrorBody(body);
        var detail = string.IsNullOrWhiteSpace(message) ? string.Empty : $" ({message})";

        return status switch
        {
            401 => new UptimeRobotAuthException(
                "UptimeRobot rejected the API key (401 Unauthorized). Check that the key is correct and has not been deleted.")
            { HttpStatus = status, ErrorCode = code },
            403 => new UptimeRobotAuthException(
                $"UptimeRobot refused access (403 Forbidden){detail}. The key may not have permission for this.")
            { HttpStatus = status, ErrorCode = code },
            429 => new UptimeRobotRateLimitException(
                "UptimeRobot's request limit was reached. The app will wait and try again automatically.",
                GetRetryAfter(response, now))
            { HttpStatus = status, ErrorCode = code },
            >= 500 => new UptimeRobotUnavailableException($"UptimeRobot is having problems right now (HTTP {status}).")
            { HttpStatus = status, ErrorCode = code },
            _ => new UptimeRobotException($"UptimeRobot returned an error (HTTP {status}){detail}.")
            { HttpStatus = status, ErrorCode = code },
        };
    }

    internal static (string? Code, string? Message) ParseErrorBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null);

            string? code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;

            string? message = null;
            if (root.TryGetProperty("message", out var m))
            {
                message = m.ValueKind switch
                {
                    JsonValueKind.String => m.GetString(),
                    JsonValueKind.Array => string.Join("; ", m.EnumerateArray()
                        .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.ToString())),
                    _ => null,
                };
            }

            if (message is { Length: > 200 }) message = message[..200] + "...";
            return (code, message);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    internal static TimeSpan GetRetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        var min = TimeSpan.FromSeconds(5);
        var max = TimeSpan.FromMinutes(15);
        var fallback = TimeSpan.FromSeconds(60);

        TimeSpan? wait = null;
        var retry = response.Headers.RetryAfter;
        if (retry?.Delta is { } delta) wait = delta;
        else if (retry?.Date is { } date) wait = date - now;
        else if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values) &&
                 double.TryParse(values.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var reset))
        {
            // Either epoch seconds or "seconds until reset".
            wait = reset > 1_000_000_000
                ? DateTimeOffset.FromUnixTimeSeconds((long)reset) - now
                : TimeSpan.FromSeconds(reset);
        }

        var result = wait ?? fallback;
        if (result < min) result = min;
        if (result > max) result = max;
        return result;
    }
}

/// <summary>Turns one JSON monitor object into a <see cref="MonitorInfo"/>, tolerating missing fields.</summary>
internal static class MonitorJson
{
    public static MonitorInfo? Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        if (!TryGetId(e, out var id)) return null;

        var name = GetString(e, "friendlyName");
        var url = GetString(e, "url");
        string? type = null;
        if (e.TryGetProperty("type", out var t))
        {
            type = t.ValueKind switch
            {
                JsonValueKind.String => t.GetString(),
                JsonValueKind.Number => t.GetRawText(),
                _ => null,
            };
        }

        var status = MonitorStatus.Unknown;
        var raw = "";
        if (e.TryGetProperty("status", out var s))
        {
            if (s.ValueKind == JsonValueKind.String)
            {
                raw = s.GetString() ?? "";
                status = MonitorStatusParser.Parse(raw);
            }
            else if (s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var code))
            {
                raw = code.ToString(CultureInfo.InvariantCulture);
                status = MonitorStatusParser.ParseLegacyCode(code);
            }
        }

        double? duration = e.TryGetProperty("currentStateDuration", out var d) && d.ValueKind == JsonValueKind.Number
            ? d.GetDouble()
            : null;

        return new MonitorInfo(id, string.IsNullOrWhiteSpace(name) ? $"Monitor #{id}" : name!, url, type,
            status, raw, duration);
    }

    private static bool TryGetId(JsonElement e, out long id)
    {
        id = 0;
        if (!e.TryGetProperty("id", out var v)) return false;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out id) && id > 0;
        if (v.ValueKind == JsonValueKind.String)
            return long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0;
        return false;
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
