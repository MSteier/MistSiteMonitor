using System.Text.Json;
using System.Text.Json.Serialization;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Polling;

namespace MistSiteMonitor.Core.Settings;

public enum RefreshIntervalOption { Seconds30, Seconds60, Minutes2, Minutes5, Manual }

public enum AppTheme { Dark, Light }

public static class RefreshIntervals
{
    public static TimeSpan? ToTimeSpan(RefreshIntervalOption option) => option switch
    {
        RefreshIntervalOption.Seconds30 => TimeSpan.FromSeconds(30),
        RefreshIntervalOption.Seconds60 => TimeSpan.FromSeconds(60),
        RefreshIntervalOption.Minutes2 => TimeSpan.FromMinutes(2),
        RefreshIntervalOption.Minutes5 => TimeSpan.FromMinutes(5),
        _ => null,
    };

    public static string DisplayName(RefreshIntervalOption option) => option switch
    {
        RefreshIntervalOption.Seconds30 => "Every 30 seconds",
        RefreshIntervalOption.Seconds60 => "Every 60 seconds (default)",
        RefreshIntervalOption.Minutes2 => "Every 2 minutes",
        RefreshIntervalOption.Minutes5 => "Every 5 minutes",
        _ => "Manual refresh only",
    };
}

/// <summary>
/// Everything the app saves between launches. Deliberately has NO API key field:
/// the key lives only in Windows Credential Manager.
/// </summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public List<long> SelectedMonitorIds { get; set; } = new();
    public RefreshIntervalOption RefreshInterval { get; set; } = RefreshIntervalOption.Seconds60;
    public bool NotificationsEnabled { get; set; } = true;
    public bool OutageNotifications { get; set; } = true;
    public bool RecoveryNotifications { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool LaunchMinimized { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    [JsonIgnore]
    public bool HasMonitorSelection => SelectedMonitorIds.Count > 0;

    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        SelectedMonitorIds = new List<long>(SelectedMonitorIds),
        RefreshInterval = RefreshInterval,
        NotificationsEnabled = NotificationsEnabled,
        OutageNotifications = OutageNotifications,
        RecoveryNotifications = RecoveryNotifications,
        StartWithWindows = StartWithWindows,
        MinimizeToTray = MinimizeToTray,
        LaunchMinimized = LaunchMinimized,
        Theme = Theme,
    };

    /// <summary>Repairs anything invalid (hand-edited or corrupted file).</summary>
    public void Normalize()
    {
        SelectedMonitorIds = MonitorService.NormalizeSelection(SelectedMonitorIds ?? new List<long>()).ToList();
        if (!Enum.IsDefined(RefreshInterval)) RefreshInterval = RefreshIntervalOption.Seconds60;
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.Dark;
        SchemaVersion = 1;
    }

    public bool ShouldNotify(Status.TransitionKind kind) =>
        NotificationsEnabled && (kind == Status.TransitionKind.WentDown ? OutageNotifications : RecoveryNotifications);
}

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON (atomic writes).</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly IAppLogger _log;

    public SettingsStore(string path, IAppLogger? log = null)
    {
        _path = path;
        _log = log ?? NullLogger.Instance;
    }

    public string FilePath => _path;

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MistTechnologies", "MistSiteMonitor");

    public static string DefaultPath => Path.Combine(DefaultDirectory, "settings.json");

    public bool Exists => File.Exists(_path);

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings();
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), JsonOptions) ?? new AppSettings();
            settings.Normalize();
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log.Warn("Settings", "Settings file could not be read; using defaults.", ex);
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var copy = settings.Clone();
        copy.Normalize();
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(copy, JsonOptions));
        File.Move(temp, _path, overwrite: true);
        _log.Info("Settings", "Settings saved.");
    }
}
