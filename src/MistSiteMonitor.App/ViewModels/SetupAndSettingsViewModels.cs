using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using MistSiteMonitor.App.Services;
using MistSiteMonitor.Core.Api;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Models;
using MistSiteMonitor.Core.Polling;
using MistSiteMonitor.Core.Security;
using MistSiteMonitor.Core.Settings;

namespace MistSiteMonitor.App.ViewModels;

/// <summary>One row in the "choose your monitors" list.</summary>
public sealed class MonitorChoiceViewModel : ObservableObject
{
    private readonly Func<MonitorChoiceViewModel, bool> _canSelect;
    private readonly Action _selectionChanged;
    private bool _isSelected;

    public MonitorChoiceViewModel(MonitorInfo monitor, Func<MonitorChoiceViewModel, bool> canSelect, Action selectionChanged)
    {
        Id = monitor.Id;
        Name = monitor.FriendlyName;
        Url = string.IsNullOrWhiteSpace(monitor.Url) ? "(no web address)" : monitor.Url!;
        StatusLabel = MonitorStatusParser.ToLabel(monitor.Status);
        Type = monitor.Type ?? "";
        _canSelect = canSelect;
        _selectionChanged = selectionChanged;
    }

    public long Id { get; }
    public string Name { get; }
    public string Url { get; }
    public string StatusLabel { get; }
    public string Type { get; }
    public string IdText => $"ID {Id}";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !_isSelected && !_canSelect(this))
            {
                OnPropertyChanged(); // bounce the checkbox back
                return;
            }
            if (SetProperty(ref _isSelected, value)) _selectionChanged();
        }
    }

    internal void SetSelectedSilently(bool value) => SetProperty(ref _isSelected, value, nameof(IsSelected));
}

/// <summary>Shared "pick up to three monitors" logic for the setup and settings windows.</summary>
public sealed class MonitorPicker : ObservableObject
{
    public const string KnownSearchHealthUrl = "https://search.misttechnologies.net/healthz";
    private string _message = "";
    private bool _isLoaded;

    public ObservableCollection<MonitorChoiceViewModel> Monitors { get; } = new();

    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public bool IsLoaded { get => _isLoaded; private set => SetProperty(ref _isLoaded, value); }
    public int SelectedCount => Monitors.Count(m => m.IsSelected);
    public bool HasValidSelection => SelectedCount is >= 1 and <= MonitorService.MaxSelectedMonitors;

    public string CountText => Monitors.Count == 0
        ? ""
        : $"{SelectedCount} of {MonitorService.MaxSelectedMonitors} selected";

    /// <summary>Selected IDs in the order they appear in the list (stable dashboard order).</summary>
    public IReadOnlyList<long> SelectedIds => Monitors.Where(m => m.IsSelected).Select(m => m.Id).ToList();

    public void Load(IEnumerable<MonitorInfo> monitors, IReadOnlyCollection<long> preselected)
    {
        Monitors.Clear();
        foreach (var m in monitors.OrderBy(m => m.FriendlyName, StringComparer.CurrentCultureIgnoreCase))
            Monitors.Add(new MonitorChoiceViewModel(m, CanSelect, OnSelectionChanged));

        var wanted = preselected.Where(id => Monitors.Any(m => m.Id == id)).ToList();
        if (wanted.Count == 0)
        {
            // Convenience: pre-tick the known SearXNG health-check monitor, matched by URL then by ID.
            var known = Monitors.FirstOrDefault(m => string.Equals(m.Url.TrimEnd('/'), KnownSearchHealthUrl, StringComparison.OrdinalIgnoreCase));
            if (known is not null) wanted.Add(known.Id);
        }
        foreach (var m in Monitors) m.SetSelectedSilently(wanted.Contains(m.Id));

        var missing = preselected.Count(id => Monitors.All(m => m.Id != id));
        Message = Monitors.Count switch
        {
            0 => "Your UptimeRobot account has no monitors yet. Create one in the UptimeRobot dashboard, then try again.",
            < 3 => $"Your account has {Monitors.Count} monitor(s). You can add more in UptimeRobot later and select them in Settings.",
            _ => missing > 0 ? "A previously selected monitor no longer exists in your account." : "",
        };
        IsLoaded = true;
        OnSelectionChanged();
    }

    private bool CanSelect(MonitorChoiceViewModel _)
    {
        if (SelectedCount < MonitorService.MaxSelectedMonitors) return true;
        Message = "You can display up to three monitors. Untick one first.";
        return false;
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HasValidSelection));
        SelectionChanged?.Invoke();
    }

    public event Action? SelectionChanged;
}

/// <summary>First-run wizard: enter the API key, test it, choose monitors.</summary>
public sealed class SetupViewModel : ObservableObject
{
    private readonly HttpClient _http;
    private readonly IAppLogger _log;
    private readonly SecretRedactor _redactor;
    private readonly string? _savedKey;
    private readonly IReadOnlyCollection<long> _preselected;
    private int _step;
    private bool _isBusy;
    private string _status = "";
    private bool _statusIsError;

    public SetupViewModel(HttpClient http, IAppLogger log, SecretRedactor redactor, string? savedKey, IReadOnlyCollection<long> preselected)
    {
        _http = http;
        _log = log;
        _redactor = redactor;
        _savedKey = savedKey;
        _preselected = preselected;
        Picker.SelectionChanged += () => OnPropertyChanged(nameof(CanFinish));
    }

    public MonitorPicker Picker { get; } = new();
    public string? ValidatedKey { get; private set; }
    public bool HasSavedKey => _savedKey is not null;

    public bool IsKeyStep => _step == 0;
    public bool IsPickStep => _step == 1;
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(CanFinish)); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool StatusIsError { get => _statusIsError; private set => SetProperty(ref _statusIsError, value); }
    public bool CanFinish => IsPickStep && !IsBusy && Picker.HasValidSelection && ValidatedKey is not null;

    public Task<bool> ConnectWithSavedKeyAsync() => _savedKey is null ? Task.FromResult(false) : ConnectAsync(_savedKey);

    public async Task<bool> ConnectAsync(string key)
    {
        if (IsBusy) return false;
        if (!ApiKeyValidator.IsPlausible(key, out var problem))
        {
            SetStatus(problem!, true);
            return false;
        }

        var trimmed = key.Trim();
        _redactor.RegisterSecret(trimmed);
        IsBusy = true;
        SetStatus("Connecting to UptimeRobot...", false);
        try
        {
            var monitors = await new UptimeRobotClient(_http, trimmed, _log).GetMonitorsAsync();
            ValidatedKey = trimmed;
            Picker.Load(monitors, _preselected);
            SetStatus($"Connected. Found {monitors.Count} monitor(s).", false);
            GoTo(1);
            return true;
        }
        catch (UptimeRobotException ex)
        {
            SetStatus(ex.Message, true);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Back() => GoTo(0);

    private void GoTo(int step)
    {
        _step = step;
        OnPropertyChanged(nameof(IsKeyStep));
        OnPropertyChanged(nameof(IsPickStep));
        OnPropertyChanged(nameof(CanFinish));
    }

    private void SetStatus(string text, bool isError)
    {
        Status = text;
        StatusIsError = isError;
    }
}

public sealed record IntervalChoice(RefreshIntervalOption Value, string Label);
public sealed record ThemeChoice(AppTheme Value, string Label);

/// <summary>The Settings window. Edits a copy of the settings; the caller applies it on Save.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly HttpClient _http;
    private readonly ICredentialStore _credentials;
    private readonly SecretRedactor _redactor;
    private readonly IAppLogger _log;
    private string _keyStatus = "";
    private bool _keyStatusIsError;
    private bool _hasSavedKey;
    private bool _isBusy;
    private string? _testedKey;
    private IntervalChoice _selectedInterval;
    private ThemeChoice _selectedTheme;

    public SettingsViewModel(AppSettings current, HttpClient http, ICredentialStore credentials, SecretRedactor redactor, IAppLogger log)
    {
        Result = current.Clone();
        _http = http;
        _credentials = credentials;
        _redactor = redactor;
        _log = log;

        Intervals = Enum.GetValues<RefreshIntervalOption>().Select(v => new IntervalChoice(v, RefreshIntervals.DisplayName(v))).ToList();
        Themes = new[] { new ThemeChoice(AppTheme.Dark, "Dark (default)"), new ThemeChoice(AppTheme.Light, "Light") };
        _selectedInterval = Intervals.First(i => i.Value == Result.RefreshInterval);
        _selectedTheme = Themes.First(t => t.Value == Result.Theme);

        try { _hasSavedKey = credentials.ReadApiKey() is not null; }
        catch (Exception ex) { _log.Warn("Settings", "Could not read saved key.", ex); }
        _keyStatus = _hasSavedKey ? "An API key is saved in Windows Credential Manager." : "No API key is saved.";
    }

    public AppSettings Result { get; }
    public MonitorPicker Picker { get; } = new();
    public IReadOnlyList<IntervalChoice> Intervals { get; }
    public IReadOnlyList<ThemeChoice> Themes { get; }
    public bool KeyChanged { get; private set; }
    public string LogFolder { get; init; } = "";

    public string KeyStatus { get => _keyStatus; private set => SetProperty(ref _keyStatus, value); }
    public bool KeyStatusIsError { get => _keyStatusIsError; private set => SetProperty(ref _keyStatusIsError, value); }
    public bool HasSavedKey { get => _hasSavedKey; private set => SetProperty(ref _hasSavedKey, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    public IntervalChoice SelectedInterval
    {
        get => _selectedInterval;
        set { if (SetProperty(ref _selectedInterval, value) && value is not null) Result.RefreshInterval = value.Value; }
    }

    public ThemeChoice SelectedTheme
    {
        get => _selectedTheme;
        set { if (SetProperty(ref _selectedTheme, value) && value is not null) Result.Theme = value.Value; }
    }

    public bool NotificationsEnabled { get => Result.NotificationsEnabled; set { Result.NotificationsEnabled = value; OnPropertyChanged(); } }
    public bool OutageNotifications { get => Result.OutageNotifications; set { Result.OutageNotifications = value; OnPropertyChanged(); } }
    public bool RecoveryNotifications { get => Result.RecoveryNotifications; set { Result.RecoveryNotifications = value; OnPropertyChanged(); } }
    public bool StartWithWindows { get => Result.StartWithWindows; set { Result.StartWithWindows = value; OnPropertyChanged(); } }
    public bool MinimizeToTray { get => Result.MinimizeToTray; set { Result.MinimizeToTray = value; OnPropertyChanged(); } }
    public bool LaunchMinimized { get => Result.LaunchMinimized; set { Result.LaunchMinimized = value; OnPropertyChanged(); } }

    public string CurrentSelectionText => Result.SelectedMonitorIds.Count == 0
        ? "No monitors selected."
        : "Currently showing monitor IDs: " + string.Join(", ", Result.SelectedMonitorIds) + ". Click LOAD MONITORS to change.";

    /// <summary>Tests a key typed into the box (or the saved key if the box is empty) and loads the monitor list.</summary>
    public async Task TestAndLoadAsync(string? typedKey)
    {
        string? key = string.IsNullOrWhiteSpace(typedKey) ? null : typedKey.Trim();
        if (key is null)
        {
            try { key = _credentials.ReadApiKey(); }
            catch (Exception ex) { SetKeyStatus("Could not read the saved key: " + ex.Message, true); return; }
        }
        if (key is null)
        {
            SetKeyStatus("Enter an API key first.", true);
            return;
        }
        if (!ApiKeyValidator.IsPlausible(key, out var problem))
        {
            SetKeyStatus(problem!, true);
            return;
        }

        _redactor.RegisterSecret(key);
        IsBusy = true;
        SetKeyStatus("Testing connection...", false);
        try
        {
            var monitors = await new UptimeRobotClient(_http, key, _log).GetMonitorsAsync();
            if (typedKey is not null && !string.IsNullOrWhiteSpace(typedKey)) _testedKey = key;
            Picker.Load(monitors, Result.SelectedMonitorIds);
            SetKeyStatus($"Connection OK. Found {monitors.Count} monitor(s)." +
                         (_testedKey is not null ? " Click SAVE KEY to keep this new key." : ""), false);
        }
        catch (UptimeRobotException ex)
        {
            SetKeyStatus(ex.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Saves a typed key to Credential Manager (testing it first if it hasn't been tested).</summary>
    public async Task<bool> SaveKeyAsync(string typedKey)
    {
        if (!ApiKeyValidator.IsPlausible(typedKey, out var problem))
        {
            SetKeyStatus(problem!, true);
            return false;
        }
        var key = typedKey.Trim();
        if (_testedKey != key) await TestAndLoadAsync(key);
        if (_testedKey != key) return false; // test failed

        try
        {
            _credentials.SaveApiKey(key);
            HasSavedKey = true;
            KeyChanged = true;
            _testedKey = null;
            SetKeyStatus("API key saved securely in Windows Credential Manager.", false);
            _log.Info("Settings", "API key saved.");
            return true;
        }
        catch (Exception ex)
        {
            SetKeyStatus("Could not save the key: " + ex.Message, true);
            return false;
        }
    }

    public void RemoveKey()
    {
        try
        {
            _credentials.DeleteApiKey();
            HasSavedKey = false;
            KeyChanged = true;
            SetKeyStatus("API key removed. The dashboard will show a connection problem until a new key is saved.", false);
            _log.Info("Settings", "API key removed.");
        }
        catch (Exception ex)
        {
            SetKeyStatus("Could not remove the key: " + ex.Message, true);
        }
    }

    /// <summary>Validates and finalises the result. Returns an error message, or null if OK.</summary>
    public string? Validate()
    {
        if (Picker.IsLoaded)
        {
            if (!Picker.HasValidSelection) return "Select between one and three monitors to display.";
            Result.SelectedMonitorIds = Picker.SelectedIds.ToList();
        }
        return null;
    }

    private void SetKeyStatus(string text, bool isError)
    {
        KeyStatus = text;
        KeyStatusIsError = isError;
    }
}
