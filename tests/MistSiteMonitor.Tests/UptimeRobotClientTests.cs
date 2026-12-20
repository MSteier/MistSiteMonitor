using System.Net;
using System.Net.Http.Headers;
using MistSiteMonitor.Core.Api;
using MistSiteMonitor.Core.Models;
using static MistSiteMonitor.Tests.Fixtures;

namespace MistSiteMonitor.Tests;

public class UptimeRobotClientTests
{
    private const string Key = "u1234567-0123456789abcdef0123456789abcdef";

    private static UptimeRobotClient Client(FakeHttpHandler handler, TimeSpan? timeout = null) =>
        new(new HttpClient(handler), Key, timeout: timeout,
            now: () => new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task ParsesMonitorList()
    {
        var handler = FakeHttpHandler.Json(ThreeMonitors("UP", "DOWN", "PAUSED"));
        var monitors = await Client(handler).GetMonitorsAsync();

        Assert.Equal(3, monitors.Count);
        var search = monitors.Single(m => m.Id == SearchId);
        Assert.Equal("Mist technologies SearXNG Search.", search.FriendlyName);
        Assert.Equal("https://search.misttechnologies.net/healthz", search.Url);
        Assert.Equal("HTTP", search.Type);
        Assert.Equal(MonitorStatus.Up, search.Status);
        Assert.Equal("search.misttechnologies.net", search.DisplayHost);
        Assert.Equal(MonitorStatus.Down, monitors.Single(m => m.Id == SiteId).Status);
        Assert.Equal(MonitorStatus.Paused, monitors.Single(m => m.Id == VodouId).Status);
    }

    [Test]
    public async Task SendsBearerTokenOverHttpsWithGetOnly()
    {
        var handler = FakeHttpHandler.Json(ThreeMonitors());
        await Client(handler).GetMonitorsAsync();

        var req = handler.Requests.Single();
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("https", req.RequestUri!.Scheme);
        Assert.Equal("api.uptimerobot.com", req.RequestUri.Host);
        Assert.Equal("/v3/monitors", req.RequestUri.AbsolutePath);
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal(Key, req.Headers.Authorization.Parameter);
    }

    [Test]
    public async Task FollowsNextLinkPagination()
    {
        var page2 = "https://api.uptimerobot.com/v3/monitors?cursor=805100001&limit=200";
        var handler = new FakeHttpHandler((req, _) => Task.FromResult(FakeHttpHandler.Response(
            req.RequestUri!.Query.Contains("cursor")
                ? MonitorList(null, MonitorJson(VodouId, "Vodou", "https://v.example", "UP"))
                : MonitorList(page2, MonitorJson(SearchId, "Search", "https://s.example", "UP"),
                    MonitorJson(SiteId, "Site", "https://m.example", "UP")))));

        var monitors = await Client(handler).GetMonitorsAsync();
        Assert.Equal(3, monitors.Count);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Test]
    public async Task FollowsRelativeNextLink()
    {
        var handler = new FakeHttpHandler((req, _) => Task.FromResult(FakeHttpHandler.Response(
            req.RequestUri!.Query.Contains("cursor")
                ? MonitorList(null, MonitorJson(SiteId, "Site", "https://m.example", "UP"))
                : MonitorList("/v3/monitors?cursor=1", MonitorJson(SearchId, "Search", "https://s.example", "UP")))));

        var monitors = await Client(handler).GetMonitorsAsync();
        Assert.Equal(2, monitors.Count);
        Assert.Equal("api.uptimerobot.com", handler.Requests[1].RequestUri!.Host);
    }

    [Test]
    public async Task NeverSendsKeyToForeignNextLink()
    {
        var handler = FakeHttpHandler.Json(MonitorList("https://evil.example.com/steal?cursor=2",
            MonitorJson(SearchId, "Search", "https://s.example", "UP")));

        var monitors = await Client(handler).GetMonitorsAsync();
        Assert.Equal(1, monitors.Count);
        Assert.Equal(1, handler.Requests.Count); // the foreign link was ignored
    }

    [Test]
    public async Task NeverFollowsPlainHttpNextLink()
    {
        var handler = FakeHttpHandler.Json(MonitorList("http://api.uptimerobot.com/v3/monitors?cursor=2",
            MonitorJson(SearchId, "Search", "https://s.example", "UP")));
        await Client(handler).GetMonitorsAsync();
        Assert.Equal(1, handler.Requests.Count);
    }

    [Test]
    public async Task InvalidApiKey_ThrowsAuthException()
    {
        var handler = FakeHttpHandler.Json("{\"code\":\"000-004\",\"message\":\"Unauthorized\"}", HttpStatusCode.Unauthorized);
        var ex = await Assert.ThrowsAsync<UptimeRobotAuthException>(() => Client(handler).GetMonitorsAsync());
        Assert.Equal(401, ex.HttpStatus);
        Assert.Equal("000-004", ex.ErrorCode);
        Assert.DoesNotContain(Key, ex.Message);
    }

    [Test]
    public async Task Forbidden_ThrowsAuthException()
    {
        var handler = FakeHttpHandler.Json("{\"message\":[\"Read-only key\"]}", HttpStatusCode.Forbidden);
        var ex = await Assert.ThrowsAsync<UptimeRobotAuthException>(() => Client(handler).GetMonitorsAsync());
        Assert.Contains("Read-only key", ex.Message);
    }

    [Test]
    public async Task RateLimited_ReadsRetryAfter()
    {
        var handler = new FakeHttpHandler((_, _) =>
        {
            var r = FakeHttpHandler.Response("{}", HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(42));
            return Task.FromResult(r);
        });
        var ex = await Assert.ThrowsAsync<UptimeRobotRateLimitException>(() => Client(handler).GetMonitorsAsync());
        Assert.Equal(TimeSpan.FromSeconds(42), ex.RetryAfter);
    }

    [Test]
    public async Task RateLimited_FallsBackToXRateLimitReset()
    {
        var handler = new FakeHttpHandler((_, _) =>
        {
            var r = FakeHttpHandler.Response("{}", HttpStatusCode.TooManyRequests);
            r.Headers.Add("X-RateLimit-Reset", "25");
            return Task.FromResult(r);
        });
        var ex = await Assert.ThrowsAsync<UptimeRobotRateLimitException>(() => Client(handler).GetMonitorsAsync());
        Assert.Equal(TimeSpan.FromSeconds(25), ex.RetryAfter);
    }

    [Test]
    public async Task ServerError_ThrowsUnavailable()
    {
        var handler = FakeHttpHandler.Json("oops", HttpStatusCode.BadGateway);
        var ex = await Assert.ThrowsAsync<UptimeRobotUnavailableException>(() => Client(handler).GetMonitorsAsync());
        Assert.Equal(502, ex.HttpStatus);
    }

    [Test]
    public async Task NetworkFailure_ThrowsUnavailable()
    {
        var handler = new FakeHttpHandler((_, _) => throw new HttpRequestException("No such host is known."));
        await Assert.ThrowsAsync<UptimeRobotUnavailableException>(() => Client(handler).GetMonitorsAsync());
    }

    [Test]
    public async Task SlowApi_ThrowsTimeout()
    {
        var handler = new FakeHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return FakeHttpHandler.Response("{}");
        });
        await Assert.ThrowsAsync<UptimeRobotTimeoutException>(
            () => Client(handler, TimeSpan.FromMilliseconds(150)).GetMonitorsAsync());
    }

    [Test]
    public async Task CallerCancellation_IsNotReportedAsTimeout()
    {
        var handler = new FakeHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return FakeHttpHandler.Response("{}");
        });
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Client(handler).GetMonitorsAsync(cts.Token));
    }

    [Test]
    public async Task MalformedJson_ThrowsResponseException()
    {
        var handler = FakeHttpHandler.Json("<html>not json</html>");
        await Assert.ThrowsAsync<UptimeRobotResponseException>(() => Client(handler).GetMonitorsAsync());
    }

    [Test]
    public async Task MissingDataArray_ThrowsResponseException()
    {
        var handler = FakeHttpHandler.Json("{\"monitors\":[]}");
        await Assert.ThrowsAsync<UptimeRobotResponseException>(() => Client(handler).GetMonitorsAsync());
    }

    [Test]
    public async Task ToleratesOddMonitorEntries()
    {
        var json = "{\"nextLink\":null,\"data\":[" +
                   "{\"id\":\"42\",\"friendlyName\":\"String id\",\"url\":\"https://a.example\",\"status\":2}," +
                   "{\"friendlyName\":\"No id\"}," +
                   "{\"id\":7,\"status\":\"BRAND_NEW_STATE\"}," +
                   "17]}";
        var monitors = await Client(FakeHttpHandler.Json(json)).GetMonitorsAsync();
        Assert.Equal(2, monitors.Count);
        Assert.Equal(MonitorStatus.Up, monitors[0].Status); // legacy numeric 2
        Assert.Equal(MonitorStatus.Unknown, monitors[1].Status);
        Assert.Equal("Monitor #7", monitors[1].FriendlyName);
    }

    [Test]
    public async Task ResponseTime_UsesLatestTimeSeriesPoint()
    {
        var handler = FakeHttpHandler.Json(
            "{\"summary\":{\"min\":100,\"max\":400,\"avg\":250},\"data_points\":3,\"from\":\"x\",\"to\":\"y\"," +
            "\"time_series\":[{\"timestamp\":\"2026-12-20T11:50:00Z\",\"value\":300}," +
            "{\"timestamp\":\"2026-12-20T11:55:00Z\",\"value\":187}," +
            "{\"timestamp\":\"2026-12-20T11:45:00Z\",\"value\":400}]}");
        var ms = await Client(handler).GetLatestResponseTimeMsAsync(SearchId);
        Assert.Equal(187d, ms);
        var uri = handler.Requests.Single().RequestUri!;
        Assert.Equal($"/v3/monitors/{SearchId}/stats/response-time", uri.AbsolutePath);
        Assert.Contains("includeTimeSeries=true", uri.Query);
    }

    [Test]
    public async Task ResponseTime_FallsBackToAverage_ThenNull()
    {
        var avg = await Client(FakeHttpHandler.Json("{\"summary\":{\"min\":null,\"max\":null,\"avg\":211.5},\"data_points\":1}"))
            .GetLatestResponseTimeMsAsync(1);
        Assert.Equal(211.5, avg);
        var none = await Client(FakeHttpHandler.Json("{\"summary\":{\"min\":null,\"max\":null,\"avg\":null},\"data_points\":0}"))
            .GetLatestResponseTimeMsAsync(1);
        Assert.Null(none);
    }

    [Test]
    public void RejectsEmptyApiKey()
    {
        Assert.Throws<ArgumentException>(() => new UptimeRobotClient(new HttpClient(), "  "));
    }
}
