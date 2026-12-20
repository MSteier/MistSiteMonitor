using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows.Input;
using System.Windows.Threading;
using MistSiteMonitor.App.Services;
using MistSiteMonitor.Core.Browsers;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Models;
using MistSiteMonitor.Core.Polling;
using MistSiteMonitor.Core.Status;

namespace MistSiteMonitor.App.ViewModels;

/// <summary>Everything the main dashboard window shows.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly ChromeLauncher _chrome;
    private readonly IAppLogger _log;
    private readonly Action<string> _showError;
    private readonly DispatcherTimer _ticker;

    private string _overallState = "Unknown";
    private string _headline = "CONNECTING";
    private string _detail = "Contacting UptimeRobot...";
    private bool _isOutage;
    private string _lastSuccessText = "Last successful update: not yet";
    private string _nextRefreshText = "";
    private bool _isRefreshing;
    private int _cardColumns = 3;
    private DateTimeOffset? _lastSuccess;
    private DateTimeOffset? _nextRefreshAt;
    private bool _manualMode;
    private bool _lastRefreshFailed;

    public MainViewModel(ChromeLauncher chrome, IAppLogger log, Action refreshNow, Action openSettings, Action<string> showError)
    {
        _chrome = chrome;
        _log = log;
        _showError = showError;
        RefreshNowCommand = new RelayCommand(refreshNow, () => !IsRefreshing);
        OpenSettingsCommand = new RelayCommand(openSettings);
        OpenDashboardCommand = new RelayCommand(OpenDashboard);

        _ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _ticker.Tick += (_, _) => UpdateTimeTexts();
        _ticker.Start();
    }

    public ObservableCollection<SiteCardViewModel> Cards { get; } = new();
    public ObservableCollection<string> DownSites { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();

    public ICommand RefreshNowCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenDashboardCommand { get; }

    public string VersionText { get; } = "v" + (Assembly.GetEntryAssembly()?
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "1.0.0");

    /// <summary>"Operational", "Outage" or "Unknown": drives the indicator colour in XAML.</summary>
    public string OverallState { get => _overallState; private set => SetProperty(ref _overallState, value); }
    public string Headline { get => _headline; private set => SetProperty(ref _headline, value); }
    public string Detail { get => _detail; private set => SetProperty(ref _detail, value); }
    public bool IsOutage { get => _isOutage; private set => SetProperty(ref _isOutage, value); }
    public string LastSuccessText { get => _lastSuccessText; private set => SetProperty(ref _lastSuccessText, value); }
    public string NextRefreshText { get => _nextRefreshText; private set => SetProperty(ref _nextRefreshText, value); }
    public int CardColumns { get => _cardColumns; private set => SetProperty(ref _cardColumns, value); }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Called (on the UI thread) whenever new status data arrives.</summary>
    public void Apply(DashboardSnapshot snapshot)
    {
        var overall = snapshot.Overall;
        OverallState = overall.Health switch
        {
            OverallHealth.Operational => "Operational",
            OverallHealth.Outage => "Outage",
            _ => "Unknown",
        };
        Headline = overall.Headline;
        Detail = overall.Detail;
        IsOutage = overall.Health == OverallHealth.Outage;
        _lastSuccess = snapshot.Connection.LastSuccess;
        _lastRefreshFailed = !snapshot.Connection.LastRefreshSucceeded;

        Replace(DownSites, overall.DownSlots.Select(s =>
            s.Info?.Url is { } url ? $"{s.DisplayName}  ({HostOf(url)}) is DOWN" : $"{s.DisplayName} is DOWN"));
        Replace(Warnings, overall.Warnings);

        // Reuse card objects when the selection is unchanged so the UI doesn't flicker.
        var ids = snapshot.Slots.Select(s => s.MonitorId).ToList();
        if (!Cards.Select(c => c.MonitorId).SequenceEqual(ids))
        {
            Cards.Clear();
            foreach (var slot in snapshot.Slots) Cards.Add(new SiteCardViewModel(slot.MonitorId, _chrome, _showError));
        }
        for (var i = 0; i < snapshot.Slots.Count; i++) Cards[i].Update(snapshot.Slots[i], snapshot.Connection.HasEverSucceeded);
        CardColumns = Math.Max(1, Cards.Count);

        UpdateTimeTexts();
    }

    /// <summary>Called (on the UI thread) when the poller starts/stops or reschedules.</summary>
    public void SetSchedule(bool isRefreshing, DateTimeOffset? nextRefreshAt, bool manualMode)
    {
        IsRefreshing = isRefreshing;
        _nextRefreshAt = nextRefreshAt;
        _manualMode = manualMode;
        UpdateTimeTexts();
    }

    private void UpdateTimeTexts()
    {
        var now = DateTimeOffset.Now;
        LastSuccessText = _lastSuccess is { } last
            ? $"Last successful update: {last.ToLocalTime().ToString("h:mm:ss tt", CultureInfo.CurrentCulture)} ({Ago(now - last)})"
            : "Last successful update: not yet";

        if (IsRefreshing) NextRefreshText = "Refreshing now...";
        else if (_nextRefreshAt is { } next)
        {
            var remaining = next - now;
            var label = _lastRefreshFailed ? "Retrying" : "Next refresh";
            NextRefreshText = remaining <= TimeSpan.Zero
                ? $"{label}: any moment"
                : $"{label} in {Duration(remaining)} (at {next.ToLocalTime().ToString("h:mm:ss tt", CultureInfo.CurrentCulture)})";
        }
        else NextRefreshText = _manualMode ? "Manual refresh only - use REFRESH NOW" : "";

        foreach (var card in Cards) card.UpdateAge(now);
    }

    private void OpenDashboard()
    {
        if (!ShellLauncher.TryOpen(AppLinks.UptimeRobotDashboard, _log, out var error) && error is not null)
            _showError(error);
    }

    private static void Replace(ObservableCollection<string> target, System.Collections.Generic.IEnumerable<string> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list)) return;
        target.Clear();
        foreach (var item in list) target.Add(item);
    }

    internal static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) ? u.Host : url;

    internal static string Ago(TimeSpan span) => span.TotalSeconds < 5 ? "just now" : Duration(span) + " ago";

    internal static string Duration(TimeSpan span)
    {
        if (span.TotalSeconds < 60) return $"{Math.Max(0, (int)span.TotalSeconds)}s";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}m {span.Seconds}s";
        return $"{(int)span.TotalHours}h {span.Minutes}m";
    }
}

/// <summary>One website card under the main indicator.</summary>
public sealed class SiteCardViewModel : ObservableObject
{
    private readonly ChromeLauncher _chrome;
    private readonly Action<string> _showError;
    private string _name = "";
    private string _url = "";
    private string? _launchUrl;
    private string _statusLabel = "NO DATA";
    private string _stateKey = "Warn";
    private string _responseTimeText = "Response time: -";
    private string _lastUpdatedText = "Last update: -";
    private string _note = "";
    private DateTimeOffset? _lastUpdated;

    public SiteCardViewModel(long monitorId, ChromeLauncher chrome, Action<string> showError)
    {
        MonitorId = monitorId;
        _chrome = chrome;
        _showError = showError;
        LaunchChromeCommand = new RelayCommand(Launch, () => _launchUrl is not null);
    }

    public long MonitorId { get; }
    public ICommand LaunchChromeCommand { get; }

    public string Name { get => _name; private set => SetProperty(ref _name, value); }
    public string Url { get => _url; private set => SetProperty(ref _url, value); }
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    /// <summary>"Up", "Down" or "Warn": drives card colours in XAML.</summary>
    public string StateKey { get => _stateKey; private set => SetProperty(ref _stateKey, value); }
    public string ResponseTimeText { get => _responseTimeText; private set => SetProperty(ref _responseTimeText, value); }
    public string LastUpdatedText { get => _lastUpdatedText; private set => SetProperty(ref _lastUpdatedText, value); }
    public string Note { get => _note; private set => SetProperty(ref _note, value); }

    public void Update(MonitorSlot slot, bool hasEverConnected)
    {
        Name = slot.DisplayName;
        _launchUrl = slot.Info?.Url;
        Url = string.IsNullOrWhiteSpace(slot.Info?.Url) ? "(no web address)" : slot.Info!.Url!;
        _lastUpdated = slot.LastUpdated;
        ResponseTimeText = slot.ResponseTimeMs is { } ms ? $"Response time: {ms:0} ms" : "Response time: -";

        if (slot.IsMissing)
        {
            StatusLabel = hasEverConnected ? "NOT FOUND" : "NO DATA";
            StateKey = "Warn";
            Note = hasEverConnected ? "This monitor is no longer in your UptimeRobot account." : "";
        }
        else
        {
            StatusLabel = MonitorStatusParser.ToLabel(slot.Status);
            StateKey = slot.Status switch
            {
                MonitorStatus.Up => "Up",
                MonitorStatus.Down => "Down",
                _ => "Warn",
            };
            Note = slot.Status switch
            {
                MonitorStatus.LooksDown => "UptimeRobot is re-checking this site.",
                MonitorStatus.Paused => "Monitoring is paused in UptimeRobot.",
                MonitorStatus.Started => "Waiting for UptimeRobot's first check.",
                MonitorStatus.Unknown => $"Unrecognised status: {slot.Info!.RawStatus}",
                _ => "",
            };
        }

        UpdateAge(DateTimeOffset.Now);
        CommandManager.InvalidateRequerySuggested();
    }

    public void UpdateAge(DateTimeOffset now)
    {
        LastUpdatedText = _lastUpdated is { } at
            ? $"Last update: {at.ToLocalTime().ToString("h:mm:ss tt", CultureInfo.CurrentCulture)} ({MainViewModel.Ago(now - at)})"
            : "Last update: -";
    }

    private void Launch()
    {
        if (!_chrome.TryLaunch(_launchUrl, out var error) && error is not null) _showError(error);
    }
}
