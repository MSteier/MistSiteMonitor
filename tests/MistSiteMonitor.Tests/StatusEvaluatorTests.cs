using MistSiteMonitor.Core.Models;
using MistSiteMonitor.Core.Status;
using static MistSiteMonitor.Tests.Fixtures;

namespace MistSiteMonitor.Tests;

public class StatusEvaluatorTests
{
    private static OverallStatus Eval(ConnectionState c, params MonitorStatus?[] statuses) =>
        StatusEvaluator.Evaluate(statuses.Select((s, i) => Slot(i + 1, s)).ToList(), c);

    [Test]
    public void AllThreeUp_IsGreen()
    {
        var r = Eval(Connected, MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Operational, r.Health);
        Assert.Equal("ALL SYSTEMS OPERATIONAL", r.Headline);
        Assert.Equal("All three monitored websites are online.", r.Detail);
        Assert.Equal(0, r.DownSlots.Count);
    }

    [Test]
    public void OneDown_IsRed_AndNamesTheSite()
    {
        var r = Eval(Connected, MonitorStatus.Up, MonitorStatus.Down, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Outage, r.Health);
        Assert.Equal("SYSTEM OUTAGE DETECTED", r.Headline);
        Assert.Equal(1, r.DownSlots.Count);
        Assert.Equal(2L, r.DownSlots[0].MonitorId);
    }

    [Test]
    public void TwoDown_IsRed_ListsBoth()
    {
        var r = Eval(Connected, MonitorStatus.Down, MonitorStatus.Up, MonitorStatus.Down);
        Assert.Equal(OverallHealth.Outage, r.Health);
        Assert.Equal(2, r.DownSlots.Count);
        Assert.Contains("2 of 3", r.Detail);
    }

    [Test]
    public void AllThreeDown_IsRed_ListsAll()
    {
        var r = Eval(Connected, MonitorStatus.Down, MonitorStatus.Down, MonitorStatus.Down);
        Assert.Equal(OverallHealth.Outage, r.Health);
        Assert.Equal(3, r.DownSlots.Count);
    }

    [Test]
    public void ApiUnavailable_NoConfirmedDown_IsAmber_NotRed()
    {
        var r = Eval(Disconnected, MonitorStatus.Up, MonitorStatus.Up, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Unknown, r.Health);
        Assert.Equal("CONNECTION PROBLEM", r.Headline);
        Assert.True(r.Warnings.Any(w => w.Contains("last status received")), "should say when the last update was");
    }

    [Test]
    public void ApiUnavailable_BeforeFirstData_IsAmber()
    {
        var r = Eval(NeverConnected, null, null, null);
        Assert.Equal(OverallHealth.Unknown, r.Health);
        Assert.Equal(1, r.Warnings.Count); // only the connection message, no "monitor not found" noise
    }

    [Test]
    public void ApiUnavailable_DoesNotHideConfirmedOutage()
    {
        var r = Eval(Disconnected, MonitorStatus.Up, MonitorStatus.Down, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Outage, r.Health);
        Assert.True(r.Warnings.Count > 0, "should still warn that data is stale");
    }

    [Test]
    public void Paused_IsAmber()
    {
        var r = Eval(Connected, MonitorStatus.Up, MonitorStatus.Paused, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Unknown, r.Health);
        Assert.True(r.Warnings.Any(w => w.Contains("paused")));
    }

    [Test]
    public void LooksDown_IsAmber_NotAConfirmedOutage()
    {
        var r = Eval(Connected, MonitorStatus.LooksDown, MonitorStatus.Up, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Unknown, r.Health);
        Assert.True(r.Warnings.Any(w => w.Contains("re-checking")));
    }

    [Test]
    public void NotCheckedYet_IsAmber()
    {
        var r = Eval(Connected, MonitorStatus.Started, MonitorStatus.Up, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Unknown, r.Health);
    }

    [Test]
    public void UnknownStatus_IsAmber()
    {
        var r = Eval(Connected, MonitorStatus.Unknown, MonitorStatus.Up, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Unknown, r.Health);
        Assert.True(r.Warnings.Any(w => w.Contains("unrecognised")));
    }

    [Test]
    public void MonitorMissingFromAccount_IsAmber_WithExplanation()
    {
        var r = Eval(Connected, MonitorStatus.Up, null, MonitorStatus.Up);
        Assert.Equal(OverallHealth.Unknown, r.Health);
        Assert.True(r.Warnings.Any(w => w.Contains("not found")));
    }

    [Test]
    public void NoSelection_IsAmber_AskingForSetup()
    {
        var r = StatusEvaluator.Evaluate(Array.Empty<MonitorSlot>(), Connected);
        Assert.Equal(OverallHealth.Unknown, r.Health);
        Assert.Equal(StatusEvaluator.NotConfiguredHeadline, r.Headline);
    }

    [Test]
    public void FewerThanThreeMonitors_StillWork()
    {
        Assert.Equal("The monitored website is online.", Eval(Connected, MonitorStatus.Up).Detail);
        Assert.Equal("Both monitored websites are online.", Eval(Connected, MonitorStatus.Up, MonitorStatus.Up).Detail);
    }

    /// <summary>Checks every combination of 7 per-slot states x 3 slots x 2 connection states (686 cases).</summary>
    [Test]
    public void EveryCombination_FollowsTheRules()
    {
        MonitorStatus?[] states =
        {
            MonitorStatus.Up, MonitorStatus.Down, MonitorStatus.LooksDown, MonitorStatus.Paused,
            MonitorStatus.Started, MonitorStatus.Unknown, null,
        };
        var cases = 0;
        foreach (var conn in new[] { Connected, Disconnected })
        foreach (var a in states)
        foreach (var b in states)
        foreach (var c in states)
        {
            var slots = new[] { a, b, c };
            var r = Eval(conn, slots);
            var anyDown = slots.Any(s => s == MonitorStatus.Down);
            var allUp = slots.All(s => s == MonitorStatus.Up);

            OverallHealth expected = anyDown ? OverallHealth.Outage
                : !conn.LastRefreshSucceeded ? OverallHealth.Unknown
                : allUp ? OverallHealth.Operational
                : OverallHealth.Unknown;

            Assert.Equal(expected, r.Health, $"case {a},{b},{c} connected={conn.LastRefreshSucceeded}");
            Assert.Equal(slots.Count(s => s == MonitorStatus.Down), r.DownSlots.Count, "down list size");
            cases++;
        }
        Assert.Equal(686, cases);
    }

    [Test]
    public void StatusParser_MapsDocumentedValues()
    {
        Assert.Equal(MonitorStatus.Up, MonitorStatusParser.Parse("UP"));
        Assert.Equal(MonitorStatus.Down, MonitorStatusParser.Parse("DOWN"));
        Assert.Equal(MonitorStatus.LooksDown, MonitorStatusParser.Parse("LOOKS_DOWN"));
        Assert.Equal(MonitorStatus.Paused, MonitorStatusParser.Parse("paused"));
        Assert.Equal(MonitorStatus.Started, MonitorStatusParser.Parse("STARTED"));
        Assert.Equal(MonitorStatus.Unknown, MonitorStatusParser.Parse("SOMETHING_NEW"));
        Assert.Equal(MonitorStatus.Unknown, MonitorStatusParser.Parse(null));
        Assert.Equal(MonitorStatus.Down, MonitorStatusParser.ParseLegacyCode(9));
        Assert.Equal(MonitorStatus.Up, MonitorStatusParser.ParseLegacyCode(2));
    }
}
