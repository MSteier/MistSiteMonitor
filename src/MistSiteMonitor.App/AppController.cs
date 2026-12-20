using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MistSiteMonitor.App.Services;
using MistSiteMonitor.App.ViewModels;
using MistSiteMonitor.App.Views;
using MistSiteMonitor.Core.Api;
using MistSiteMonitor.Core.Browsers;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Polling;
using MistSiteMonitor.Core.Security;
using MistSiteMonitor.Core.Settings;
using MistSiteMonitor.Core.Status;

namespace MistSiteMonitor.App;

/// <summary>
/// Composition root: creates every service once and wires them together
/// (manual dependency injection - no container needed for an app this size).
/// </summary>
public sealed class AppController : IDisposable
{
    private const string Category = "App";

    private readonly Application _app;
    private readonly SecretRedactor _redactor = new();
    private readonly IAppLogger _log;
    private readonly SettingsStore _settingsStore;
    private readonly ICredentialStore _credentials;
    private readonly HttpClient _http;
    private readonly ChromeLauncher _chrome;
    private readonly string _logFolder;

    private AppSettings _settings;
    private volatile string? _apiKey;
    private MonitorService? _service;
    private PollingScheduler? _scheduler;
    private MainViewModel? _viewModel;
    private MainWindow? _window;
    private TrayIconManager? _tray;
    private bool _exiting;
    private bool _disposed;

    public AppController(Application app)
    {
        _app = app;
        var dataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MistTechnologies", "MistSiteMonitor");
        _logFolder = Path.Combine(dataRoot, "logs");
        _log = new FileLogger(_logFolder, _redactor);
        _settingsStore = new SettingsStore(SettingsStore.DefaultPath, _log);
        _credentials = new WindowsCredentialStore();
        _chrome = new ChromeLauncher(_log);

        // One HttpClient for the whole app. Per-request timeouts live in UptimeRobotClient.
        // Certificate validation is left at the secure default.
        _http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        _settings = _settingsStore.Load();
    }

    public void Start(bool startedByWindows)
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";
        _log.Info(Category, $"Mist Site Monitor {version} starting (startedByWindows={startedByWindows}).");
        ThemeManager.Apply(_settings.Theme);

        _apiKey = SafeReadKey();
        _redactor.RegisterSecret(_apiKey);

        // First launch (or the key/monitor selection is missing): run the setup wizard.
        if (_apiKey is null || !_settings.HasMonitorSelection)
        {
            if (!RunSetup())
            {
                _log.Info(Category, "Setup cancelled; exiting.");
                _app.Shutdown();
                return;
            }
        }

        var service = _service = new MonitorService(CreateClient, _log);
        service.SetSelection(_settings.SelectedMonitorIds);
        var scheduler = _scheduler = new PollingScheduler(ct => service.RefreshAsync(ct),
            RefreshIntervals.ToTimeSpan(_settings.RefreshInterval), _log);

        var viewModel = _viewModel = new MainViewModel(_chrome, _log, RefreshNow, OpenSettings, ShowError);
        var window = _window = new MainWindow(viewModel);
        window.Closing += OnWindowClosing;
        window.StateChanged += OnWindowStateChanged;

        var tray = _tray = new TrayIconManager(ShowMainWindow, RefreshNow, OpenDashboard, () => _ = ExitAsync());

        service.SnapshotChanged += snapshot => OnUi(() =>
        {
            viewModel.Apply(snapshot);
            tray.SetHealth(snapshot.Overall.Health, snapshot.Overall.Headline);
        });
        service.TransitionDetected += transition => OnUi(() => Notify(transition));
        scheduler.StateChanged += () => OnUi(() =>
            viewModel.SetSchedule(scheduler.IsRefreshing, scheduler.NextRefreshAt, scheduler.Interval is null));

        viewModel.Apply(service.Current);
        tray.SetHealth(service.Current.Overall.Health, service.Current.Overall.Headline);
        StartupRegistration.Apply(_settings.StartWithWindows, _log);

        var startHidden = startedByWindows || _settings.LaunchMinimized;
        if (startHidden && _settings.MinimizeToTray)
        {
            // Stay in the tray; the icon colour shows status.
        }
        else
        {
            window.Show();
            if (startHidden) window.WindowState = WindowState.Minimized;
        }

        scheduler.Start(); // first refresh happens immediately
    }

    // ------------------------------------------------------------------ setup / settings

    private bool RunSetup()
    {
        var vm = new SetupViewModel(_http, _log, _redactor, _apiKey, _settings.SelectedMonitorIds);
        var window = new SetupWindow(vm, _log);
        if (window.ShowDialog() != true || vm.ValidatedKey is null) return false;

        try
        {
            if (vm.ValidatedKey != _apiKey) _credentials.SaveApiKey(vm.ValidatedKey);
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException)
        {
            _log.Error(Category, "Could not save the API key.", ex);
            MessageBox.Show("The API key could not be saved to Windows Credential Manager:\n\n" + ex.Message,
                "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        _apiKey = vm.ValidatedKey;
        _settings.SelectedMonitorIds = vm.Picker.SelectedIds.ToList();
        SaveSettings();
        _log.Info(Category, $"Setup complete with {_settings.SelectedMonitorIds.Count} monitor(s).");
        return true;
    }

    private void OpenSettings()
    {
        var vm = new SettingsViewModel(_settings, _http, _credentials, _redactor, _log) { LogFolder = _logFolder };
        var window = new SettingsWindow(vm, _log);
        if (_window is { IsVisible: true }) window.Owner = _window;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var saved = window.ShowDialog() == true;

        // Key changes (save/remove) take effect immediately, even if Cancel was pressed.
        if (vm.KeyChanged)
        {
            _apiKey = SafeReadKey();
            _redactor.RegisterSecret(_apiKey);
            _service?.ResetConnection(_apiKey is null ? "No UptimeRobot API key is saved. Open Settings to add one." : "Reconnecting with the new API key...");
        }

        if (saved)
        {
            var themeChanged = vm.Result.Theme != _settings.Theme;
            var intervalChanged = vm.Result.RefreshInterval != _settings.RefreshInterval;
            _settings = vm.Result;
            SaveSettings();
            if (themeChanged) ThemeManager.Apply(_settings.Theme);
            StartupRegistration.Apply(_settings.StartWithWindows, _log);
            _service?.SetSelection(_settings.SelectedMonitorIds);
            if (_scheduler is not null)
            {
                if (intervalChanged) _scheduler.Interval = RefreshIntervals.ToTimeSpan(_settings.RefreshInterval); // also refreshes
                else _scheduler.TriggerNow();
            }
        }
        else if (vm.KeyChanged)
        {
            _scheduler?.TriggerNow();
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error(Category, "Could not save settings.", ex);
            ShowError("Your settings could not be saved: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ actions

    private IUptimeRobotClient? CreateClient()
    {
        var key = _apiKey;
        return key is null ? null : new UptimeRobotClient(_http, key, _log);
    }

    private string? SafeReadKey()
    {
        try
        {
            return _credentials.ReadApiKey();
        }
        catch (Win32Exception ex)
        {
            _log.Error(Category, "Could not read the API key from Credential Manager.", ex);
            return null;
        }
    }

    private void RefreshNow() => _scheduler?.TriggerNow();

    private void OpenDashboard()
    {
        if (!ShellLauncher.TryOpen(AppLinks.UptimeRobotDashboard, _log, out var error) && error is not null) ShowError(error);
    }

    private void Notify(StatusTransition transition)
    {
        if (!_settings.ShouldNotify(transition.Kind)) return;
        var (title, body) = NotificationText.For(transition);
        _tray?.ShowNotification(title, body, transition.Kind == TransitionKind.WentDown);
    }

    private void ShowError(string message)
    {
        var owner = _window is { IsVisible: true } ? _window : null;
        if (owner is not null) MessageBox.Show(owner, message, "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowMainWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;  // bring to front reliably
        _window.Topmost = false;
        _window.Focus();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (_window is { WindowState: WindowState.Minimized } && _settings.MinimizeToTray)
        {
            _window.Hide();
            _tray?.ShowStillRunningHint();
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        if (_settings.MinimizeToTray)
        {
            _window?.Hide();
            _tray?.ShowStillRunningHint();
        }
        else
        {
            _ = ExitAsync();
        }
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _log.Info(Category, "Exiting.");
        _tray?.Dispose();
        if (_scheduler is not null)
        {
            var stop = _scheduler.StopAsync();
            await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(3)));
        }
        _window?.Close();
        _app.Shutdown();
    }

    private void OnUi(Action action)
    {
        if (_disposed) return;
        _app.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) action();
        });
    }

    public void LogFatal(Exception? ex) => _log.Error(Category, "Unhandled exception.", ex);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tray?.Dispose();
        try { _scheduler?.StopAsync().Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        _http.Dispose();
    }
}
