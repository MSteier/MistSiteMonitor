using System.Net;
using MistSiteMonitor.Core.Api;
using MistSiteMonitor.Core.Models;
using MistSiteMonitor.Core.Polling;
using MistSiteMonitor.Core.Status;
using static MistSiteMonitor.Tests.Fixtures;

namespace MistSiteMonitor.Tests;

public class TransitionTrackerTests
{
    [Test]
    public void WentDown_NotifiesOnce_ForOngoingOutage()
    {
        var t = new TransitionTracker();
        var first = t.Update(new[] { Info(1, MonitorStatus.Down) });
        var second = t.Update(new[] { Info(1, MonitorStatus.Down) });
        var third = t.Update(new[] { Info(1, MonitorStatus.Down) });
        Assert.Equal(1, first.Count);
        Assert.Equal(TransitionKind.WentDown, first[0].Kind);
        Assert.Equal(0, second.Count);
        Assert.Equal(0, third.Count);
    }

    [Test]
    public void Recovery_NotifiesOnce()
    {
        var t = new TransitionTracker();
        t.Update(new[] { Info(1, MonitorStatus.Down) });
        var rec = t.Update(new[] { Info(1, MonitorStatus.Up) });
        var again = t.Update(new[] { Info(1, MonitorStatus.Up) });
        Assert.Equal(TransitionKind.Recovered, rec.Single().Kind);
        Assert.Equal(0, again.Count);
    }

    [Test]
    public void DownAgainAfterRecovery_NotifiesAgain()
    {
        var t = new TransitionTracker();
        t.Update(new[] { Info(1, MonitorStatus.Down) });
        t.Update(new[] { Info(1, MonitorStatus.Up) });
        var second = t.Update(new[] { Info(1, MonitorStatus.Down) });
        Assert.Equal(TransitionKind.WentDown, second.Single().Kind);
    }

    [Test]
    public void UpWithoutPriorOutage_IsSilent()
    {
        var t = new TransitionTracker();
        Assert.Equal(0, t.Update(new[] { Info(1, MonitorStatus.Up) }).Count);
    }

    [Test]
    public void FlappingThroughLooksDownOrPaused_DoesNotDuplicate()
    {
        var t = new TransitionTracker();
        Assert.Equal(1, t.Update(new[] { Info(1, MonitorStatus.Down) }).Count);
        Assert.Equal(0, t.Update(new[] { Info(1, MonitorStatus.LooksDown) }).Count);
        Assert.Equal(0, t.Update(new[] { Info(1, MonitorStatus.Down) }).Count);
        Assert.Equal(0, t.Update(new[] { Info(1, MonitorStatus.Paused) }).Count);
        Assert.Equal(TransitionKind.Recovered, t.Update(new[] { Info(1, MonitorStatus.Up) }).Single().Kind);
    }

    [Test]
    public void MultipleSitesTrackedIndependently()
    {
        var t = new TransitionTracker();
        var a = t.Update(new[] { Info(1, MonitorStatus.Down), Info(2, MonitorStatus.Down), Info(3, MonitorStatus.Up) });
        Assert.Equal(2, a.Count);
        var b = t.Update(new[] { Info(1, MonitorStatus.Up), Info(2, MonitorStatus.Down), Info(3, MonitorStatus.Down) });
        Assert.Equal(2, b.Count);
        Assert.True(b.Any(x => x.MonitorId == 1 && x.Kind == TransitionKind.Recovered));
        Assert.True(b.Any(x => x.MonitorId == 3 && x.Kind == TransitionKind.WentDown));
    }

    [Test]
    public void NotificationText_MatchesSpec()
    {
        var down = new StatusTransition(1, "Search", "https://search.misttechnologies.net/healthz",
            "search.misttechnologies.net", TransitionKind.WentDown);
        var (title, body) = NotificationText.For(down);
        Assert.Equal("MIST TECHNOLOGIES ALERT", title);
        Assert.Equal("Website DOWN:\nsearch.misttechnologies.net", body);

        var (rt, rb) = NotificationText.For(down with { Kind = TransitionKind.Recovered });
        Assert.Equal("MIST TECHNOLOGIES RECOVERED", rt);
        Assert.Equal("Website ONLINE:\nsearch.misttechnologies.net", rb);
    }
}

public class MonitorServiceTests
{
    private sealed class ScriptedClient : IUptimeRobotClient
    {
        public Func<Task<IReadOnlyList<MonitorInfo>>> Monitors { get; set; } =
            () => Task.FromResult<IReadOnlyList<MonitorInfo>>(Array.Empty<MonitorInfo>());
        public int MonitorCalls;
        public int ResponseTimeCalls;
        public double? ResponseTime = 150;

        public async Task<IReadOnlyList<MonitorInfo>> GetMonitorsAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref MonitorCalls);
            return await Monitors();
        }

        public Task<double?> GetLatestResponseTimeMsAsync(long id, CancellationToken ct = default)
        {
            Interlocked.Increment(ref ResponseTimeCalls);
            return Task.FromResult(ResponseTime);
        }
    }

    private static IReadOnlyList<MonitorInfo> Three(MonitorStatus a, MonitorStatus b, MonitorStatus c) =>
        new[] { Info(SearchId, a), Info(SiteId, b), Info(VodouId, c) };

    private static (MonitorService Service, ScriptedClient Client, ManualClock Clock) Create(int budget = 100)
    {
        var clock = new ManualClock();
        var client = new ScriptedClient();
        var service = new MonitorService(() => client, now: () => clock.Now,
            budget: new RequestBudget(budget, now: () => clock.Now));
        service.SetSelection(new[] { SearchId, SiteId, VodouId });
        return (service, client, clock);
    }

    [Test]
    public async Task SuccessfulRefresh_ProducesGreenSnapshot()
    {
        var (service, client, _) = Create();
        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up));
        var outcome = await service.RefreshAsync();
        Assert.Equal(RefreshOutcomeKind.Success, outcome.Kind);
        Assert.Equal(OverallHealth.Operational, service.Current.Overall.Health);
        Assert.Equal(150d, service.Current.Slots[0].ResponseTimeMs);
    }

    [Test]
    public async Task ApiFailure_PreservesLastKnownStatuses()
    {
        var (service, client, clock) = Create();
        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up));
        await service.RefreshAsync();
        var lastSuccess = service.Current.Connection.LastSuccess;

        clock.Advance(TimeSpan.FromMinutes(1));
        client.Monitors = () => throw new UptimeRobotUnavailableException("Could not reach UptimeRobot.");
        var outcome = await service.RefreshAsync();

        Assert.Equal(RefreshOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(OverallHealth.Unknown, service.Current.Overall.Health);
        Assert.Equal(MonitorStatus.Up, service.Current.Slots[0].Status); // kept
        Assert.Equal(lastSuccess, service.Current.Connection.LastSuccess);
    }

    [Test]
    public async Task ApiFailure_KeepsConfirmedOutageRed()
    {
        var (service, client, _) = Create();
        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Down, MonitorStatus.Up));
        await service.RefreshAsync();
        client.Monitors = () => throw new UptimeRobotTimeoutException("timeout");
        await service.RefreshAsync();
        Assert.Equal(OverallHealth.Outage, service.Current.Overall.Health);
    }

    [Test]
    public async Task InvalidKey_IsAmberWithMessage()
    {
        var (service, client, _) = Create();
        client.Monitors = () => throw new UptimeRobotAuthException("UptimeRobot rejected the API key.");
        var outcome = await service.RefreshAsync();
        Assert.Equal(RefreshOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(OverallHealth.Unknown, service.Current.Overall.Health);
        Assert.True(service.Current.Overall.Warnings.Any(w => w.Contains("rejected")));
    }

    [Test]
    public async Task OverlappingRefreshes_AreSkipped()
    {
        var (service, client, _) = Create();
        var gate = new TaskCompletionSource();
        client.Monitors = async () =>
        {
            await gate.Task;
            return Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up);
        };

        var first = service.RefreshAsync();
        var second = await service.RefreshAsync();
        gate.SetResult();
        await first;

        Assert.Equal(RefreshOutcomeKind.Skipped, second.Kind);
        Assert.Equal(1, client.MonitorCalls);
    }

    [Test]
    public async Task RateLimit_BlocksFurtherCallsUntilRetryAfter()
    {
        var (service, client, clock) = Create();
        client.Monitors = () => throw new UptimeRobotRateLimitException("slow down", TimeSpan.FromSeconds(40));
        var first = await service.RefreshAsync();
        Assert.Equal(RefreshOutcomeKind.RateLimited, first.Kind);
        Assert.Equal(TimeSpan.FromSeconds(40), first.RetryAfter);

        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up));
        var blocked = await service.RefreshAsync();
        Assert.Equal(RefreshOutcomeKind.RateLimited, blocked.Kind);
        Assert.Equal(1, client.MonitorCalls); // no request sent while blocked

        clock.Advance(TimeSpan.FromSeconds(41));
        Assert.Equal(RefreshOutcomeKind.Success, (await service.RefreshAsync()).Kind);
    }

    [Test]
    public async Task ClientSideBudget_PreventsExceedingLimit()
    {
        var (service, client, _) = Create(budget: 2);
        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up));
        Assert.Equal(RefreshOutcomeKind.Success, (await service.RefreshAsync()).Kind);
        Assert.Equal(RefreshOutcomeKind.Success, (await service.RefreshAsync()).Kind);
        Assert.Equal(RefreshOutcomeKind.RateLimited, (await service.RefreshAsync()).Kind);
        Assert.Equal(2, client.MonitorCalls);
        Assert.Equal(0, client.ResponseTimeCalls); // reserve kept for status polls
    }

    [Test]
    public async Task ResponseTimes_RefreshOnSlowSchedule()
    {
        var (service, client, clock) = Create();
        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up));
        await service.RefreshAsync();
        Assert.Equal(3, client.ResponseTimeCalls);

        clock.Advance(TimeSpan.FromMinutes(1));
        await service.RefreshAsync();
        Assert.Equal(3, client.ResponseTimeCalls); // not again yet

        clock.Advance(TimeSpan.FromMinutes(5));
        await service.RefreshAsync();
        Assert.Equal(6, client.ResponseTimeCalls);
    }

    [Test]
    public async Task Transitions_RaisedOncePerOutage()
    {
        var (service, client, _) = Create();
        var events = new List<StatusTransition>();
        service.TransitionDetected += events.Add;

        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up));
        await service.RefreshAsync();
        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Down, MonitorStatus.Up, MonitorStatus.Up));
        await service.RefreshAsync();
        await service.RefreshAsync();
        await service.RefreshAsync();
        client.Monitors = () => Task.FromResult(Three(MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up));
        await service.RefreshAsync();

        Assert.Equal(2, events.Count);
        Assert.Equal(TransitionKind.WentDown, events[0].Kind);
        Assert.Equal(TransitionKind.Recovered, events[1].Kind);
    }

    [Test]
    public async Task ConnectionFailure_RaisesNoTransitions()
    {
        var (service, client, _) = Create();
        var events = new List<StatusTransition>();
        service.TransitionDetected += events.Add;
        client.Monitors = () => throw new UptimeRobotUnavailableException("down");
        await service.RefreshAsync();
        Assert.Equal(0, events.Count);
    }

    [Test]
    public async Task DeletedMonitor_ShowsAsMissing()
    {
        var (service, client, _) = Create();
        client.Monitors = () => Task.FromResult<IReadOnlyList<MonitorInfo>>(new[] { Info(SearchId, MonitorStatus.Up), Info(SiteId, MonitorStatus.Up) });
        await service.RefreshAsync();
        Assert.True(service.Current.Slots[2].IsMissing);
        Assert.Equal(OverallHealth.Unknown, service.Current.Overall.Health);
    }

    [Test]
    public async Task NoApiKey_ReportsNotConfigured()
    {
        var service = new MonitorService(() => null);
        service.SetSelection(new[] { 1L });
        var outcome = await service.RefreshAsync();
        Assert.Equal(RefreshOutcomeKind.NotConfigured, outcome.Kind);
        Assert.True(service.Current.Overall.Warnings.Any(w => w.Contains("API key")));
    }

    [Test]
    public void Selection_IsDeduplicatedAndCappedAtThree()
    {
        var ids = MonitorService.NormalizeSelection(new long[] { 5, 5, -1, 0, 6, 7, 8 });
        Assert.Equal("5,6,7", string.Join(",", ids));
    }

    [Test]
    public async Task EndToEnd_WithRealClientAndFakeHttp()
    {
        var handler = new FakeHttpHandler((req, _) => Task.FromResult(FakeHttpHandler.Response(
            req.RequestUri!.AbsolutePath.EndsWith("/response-time")
                ? "{\"summary\":{\"min\":1,\"max\":2,\"avg\":95},\"data_points\":1}"
                : ThreeMonitors("UP", "DOWN", "UP"))));
        var http = new HttpClient(handler);
        var service = new MonitorService(() => new UptimeRobotClient(http, "u1-abcdefabcdefabcdefabcdef"));
        service.SetSelection(new[] { SearchId, SiteId, VodouId });

        await service.RefreshAsync();
        var snap = service.Current;
        Assert.Equal(OverallHealth.Outage, snap.Overall.Health);
        Assert.Equal("Mist Technologies Website", snap.Overall.DownSlots.Single().DisplayName);
        Assert.Equal(95d, snap.Slots[0].ResponseTimeMs);
        Assert.True(handler.Requests.All(r => r.Method == HttpMethod.Get), "app must only read");
    }
}

public class SchedulerTests
{
    [Test]
    public void Backoff_SuccessUsesInterval()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), BackoffPolicy.NextDelay(TimeSpan.FromSeconds(60), RefreshOutcome.Success, 0));
        Assert.Null(BackoffPolicy.NextDelay(null, RefreshOutcome.Success, 0));
    }

    [Test]
    public void Backoff_FailuresGrowThenCap()
    {
        var f = new RefreshOutcome(RefreshOutcomeKind.Failed);
        Assert.Equal(TimeSpan.FromSeconds(30), BackoffPolicy.NextDelay(TimeSpan.FromSeconds(60), f, 1));
        Assert.Equal(TimeSpan.FromSeconds(60), BackoffPolicy.NextDelay(TimeSpan.FromSeconds(60), f, 2));
        Assert.Equal(TimeSpan.FromMinutes(2), BackoffPolicy.NextDelay(TimeSpan.FromSeconds(60), f, 3));
        Assert.Equal(TimeSpan.FromMinutes(5), BackoffPolicy.NextDelay(TimeSpan.FromSeconds(60), f, 9));
        Assert.Equal(TimeSpan.FromSeconds(30), BackoffPolicy.NextDelay(null, f, 1)); // keeps reconnecting in manual mode
    }

    [Test]
    public void Backoff_RateLimitHonoursRetryAfter()
    {
        var r = new RefreshOutcome(RefreshOutcomeKind.RateLimited, TimeSpan.FromSeconds(90));
        Assert.Equal(TimeSpan.FromSeconds(90), BackoffPolicy.NextDelay(TimeSpan.FromSeconds(30), r, 1));
        Assert.Equal(TimeSpan.FromMinutes(2), BackoffPolicy.NextDelay(TimeSpan.FromMinutes(2), r, 1));
    }

    [Test]
    public async Task Scheduler_RunsImmediately_AndTriggerNowWorksInManualMode()
    {
        var runs = 0;
        var second = new TaskCompletionSource();
        await using var scheduler = new PollingScheduler(_ =>
        {
            if (Interlocked.Increment(ref runs) == 2) second.TrySetResult();
            return Task.FromResult(RefreshOutcome.Success);
        }, interval: null);

        scheduler.Start();
        await Task.Delay(200);
        Assert.Equal(1, runs);
        Assert.Null(scheduler.NextRefreshAt); // manual mode: nothing scheduled

        scheduler.TriggerNow();
        await Task.WhenAny(second.Task, Task.Delay(3000));
        Assert.Equal(2, runs);
    }

    [Test]
    public async Task Scheduler_PollsOnInterval()
    {
        var runs = 0;
        await using var scheduler = new PollingScheduler(_ =>
        {
            Interlocked.Increment(ref runs);
            return Task.FromResult(RefreshOutcome.Success);
        }, TimeSpan.FromMilliseconds(100));
        scheduler.Start();
        await Task.Delay(650);
        await scheduler.StopAsync();
        Assert.True(runs >= 4, $"expected several polls, got {runs}");
    }

    [Test]
    public async Task Scheduler_TriggerDuringRefresh_DoesNotOverlap()
    {
        var concurrent = 0;
        var maxConcurrent = 0;
        var runs = 0;
        await using var scheduler = new PollingScheduler(async _ =>
        {
            var now = Interlocked.Increment(ref concurrent);
            maxConcurrent = Math.Max(maxConcurrent, now);
            await Task.Delay(100);
            Interlocked.Decrement(ref concurrent);
            Interlocked.Increment(ref runs);
            return RefreshOutcome.Success;
        }, interval: null);

        scheduler.Start();
        for (var i = 0; i < 10; i++) scheduler.TriggerNow();
        await Task.Delay(500);
        Assert.Equal(1, maxConcurrent);
        Assert.True(runs <= 3, $"triggers should coalesce, got {runs} runs");
    }

    [Test]
    public async Task Scheduler_SurvivesExceptions()
    {
        var runs = 0;
        await using var scheduler = new PollingScheduler(_ =>
        {
            Interlocked.Increment(ref runs);
            throw new InvalidOperationException("boom");
        }, interval: null);
        scheduler.Start();
        await Task.Delay(200);
        Assert.Equal(RefreshOutcomeKind.Failed, scheduler.LastOutcome!.Kind);
        Assert.NotNull(scheduler.NextRefreshAt); // retry scheduled
    }

    [Test]
    public async Task Scheduler_StopsCleanly()
    {
        var scheduler = new PollingScheduler(_ => Task.FromResult(RefreshOutcome.Success), TimeSpan.FromSeconds(60));
        scheduler.Start();
        await Task.Delay(100);
        var stop = scheduler.StopAsync();
        var finished = await Task.WhenAny(stop, Task.Delay(2000));
        Assert.True(finished == stop, "StopAsync should return promptly");
        await scheduler.DisposeAsync();
    }
}
