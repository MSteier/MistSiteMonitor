using MistSiteMonitor.Core.Browsers;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Security;
using MistSiteMonitor.Core.Settings;
using MistSiteMonitor.Core.Status;

namespace MistSiteMonitor.Tests;

public class SettingsTests
{
    private static string TempFile() =>
        Path.Combine(Path.GetTempPath(), "mist-tests-" + Guid.NewGuid().ToString("N"), "settings.json");

    [Test]
    public void SaveAndLoad_RoundTrips()
    {
        var path = TempFile();
        var store = new SettingsStore(path);
        var s = new AppSettings
        {
            SelectedMonitorIds = new() { 805097198, 2, 3 },
            RefreshInterval = RefreshIntervalOption.Minutes2,
            NotificationsEnabled = true,
            RecoveryNotifications = false,
            StartWithWindows = true,
            LaunchMinimized = true,
            Theme = AppTheme.Light,
        };
        store.Save(s);

        var loaded = new SettingsStore(path).Load();
        Assert.Equal("805097198,2,3", string.Join(",", loaded.SelectedMonitorIds));
        Assert.Equal(RefreshIntervalOption.Minutes2, loaded.RefreshInterval);
        Assert.False(loaded.RecoveryNotifications);
        Assert.True(loaded.StartWithWindows);
        Assert.True(loaded.LaunchMinimized);
        Assert.Equal(AppTheme.Light, loaded.Theme);
    }

    [Test]
    public void MissingFile_GivesDefaults()
    {
        var s = new SettingsStore(TempFile()).Load();
        Assert.Equal(RefreshIntervalOption.Seconds60, s.RefreshInterval);
        Assert.Equal(AppTheme.Dark, s.Theme);
        Assert.True(s.MinimizeToTray);
        Assert.True(s.NotificationsEnabled);
        Assert.False(s.HasMonitorSelection);
    }

    [Test]
    public void CorruptFile_GivesDefaults()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ this is not json");
        var s = new SettingsStore(path).Load();
        Assert.Equal(RefreshIntervalOption.Seconds60, s.RefreshInterval);
    }

    [Test]
    public void InvalidValues_AreRepaired()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"selectedMonitorIds\":[9,9,-4,10,11,12],\"refreshInterval\":\"Seconds60\",\"theme\":\"Dark\"}");
        var s = new SettingsStore(path).Load();
        Assert.Equal("9,10,11", string.Join(",", s.SelectedMonitorIds));
    }

    [Test]
    public void SettingsFile_NeverContainsApiKey()
    {
        var path = TempFile();
        new SettingsStore(path).Save(new AppSettings { SelectedMonitorIds = new() { 1 } });
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("apiKey", text);
        Assert.DoesNotContain("ApiKey", text);
        Assert.False(typeof(AppSettings).GetProperties().Any(p => p.Name.Contains("Key", StringComparison.OrdinalIgnoreCase)),
            "AppSettings must not have a key property");
    }

    [Test]
    public void IntervalOptions_MapToSpec()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), RefreshIntervals.ToTimeSpan(RefreshIntervalOption.Seconds30));
        Assert.Equal(TimeSpan.FromSeconds(60), RefreshIntervals.ToTimeSpan(RefreshIntervalOption.Seconds60));
        Assert.Equal(TimeSpan.FromMinutes(2), RefreshIntervals.ToTimeSpan(RefreshIntervalOption.Minutes2));
        Assert.Equal(TimeSpan.FromMinutes(5), RefreshIntervals.ToTimeSpan(RefreshIntervalOption.Minutes5));
        Assert.Null(RefreshIntervals.ToTimeSpan(RefreshIntervalOption.Manual));
    }

    [Test]
    public void NotificationSettings_AreRespected()
    {
        var s = new AppSettings();
        Assert.True(s.ShouldNotify(TransitionKind.WentDown));
        s.RecoveryNotifications = false;
        Assert.False(s.ShouldNotify(TransitionKind.Recovered));
        Assert.True(s.ShouldNotify(TransitionKind.WentDown));
        s.NotificationsEnabled = false;
        Assert.False(s.ShouldNotify(TransitionKind.WentDown));
    }
}

public class BrowserTests
{
    private static ChromeLocator Locator(IEnumerable<string?> registry, Dictionary<string, string> env, HashSet<string> files) =>
        new(() => registry, v => env.GetValueOrDefault(v), files.Contains);

    [Test]
    public void FindsChromeViaRegistryAppPaths()
    {
        var path = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        var loc = Locator(new[] { $"\"{path}\"" }, new(), new() { path });
        Assert.Equal(path, loc.FindChrome());
    }

    [Test]
    public void FallsBackToProgramFiles()
    {
        var root = "/pf";
        var expected = Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
        var loc = Locator(new string?[] { null }, new() { ["ProgramFiles"] = root }, new() { expected });
        Assert.Equal(expected, loc.FindChrome());
    }

    [Test]
    public void FallsBackToPerUserInstall()
    {
        var root = "/users/mike/appdata/local";
        var expected = Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
        var loc = Locator(Array.Empty<string>(), new() { ["LocalAppData"] = root }, new() { expected });
        Assert.Equal(expected, loc.FindChrome());
    }

    [Test]
    public void IgnoresStaleRegistryEntryAndOtherBrowsers()
    {
        var loc = Locator(new[] { @"C:\Gone\chrome.exe", @"C:\Program Files\Mozilla Firefox\firefox.exe" },
            new(), new() { @"C:\Program Files\Mozilla Firefox\firefox.exe" });
        Assert.Null(loc.FindChrome());
    }

    [Test]
    public void RegistryValueWithArguments_IsCleaned()
    {
        Assert.Equal(@"C:\x\chrome.exe", ChromeLocator.CleanExecutablePath("\"C:\\x\\chrome.exe\" --profile-directory=Default"));
        Assert.Equal(@"C:\x\chrome.exe", ChromeLocator.CleanExecutablePath(@"C:\x\chrome.exe --flag"));
        Assert.Null(ChromeLocator.CleanExecutablePath("  "));
    }

    [Test]
    public void LaunchPlan_PassesUrlAsSingleArgument()
    {
        var (file, args) = ChromeLaunchPlan.Build(@"C:\chrome.exe", new Uri("https://search.misttechnologies.net/healthz"));
        Assert.Equal(@"C:\chrome.exe", file);
        Assert.Equal(1, args.Count);
        Assert.Equal("https://search.misttechnologies.net/healthz", args[0]);
    }

    [Test]
    public void UrlGuard_AllowsOnlyWebAddresses()
    {
        Assert.True(UrlGuard.TryGetWebUrl("https://search.misttechnologies.net/healthz", out _));
        Assert.True(UrlGuard.TryGetWebUrl("http://example.com", out _));
        Assert.False(UrlGuard.TryGetWebUrl("javascript:alert(1)", out _));
        Assert.False(UrlGuard.TryGetWebUrl("file:///C:/Windows/System32/cmd.exe", out _));
        Assert.False(UrlGuard.TryGetWebUrl("ftp://example.com", out _));
        Assert.False(UrlGuard.TryGetWebUrl("/relative/path", out _));
        Assert.False(UrlGuard.TryGetWebUrl(null, out _));
    }

    [Test]
    public void DashboardLink_IsHttpsUptimeRobot()
    {
        Assert.True(UrlGuard.TryGetWebUrl(AppLinks.UptimeRobotDashboard, out var u));
        Assert.Equal("https", u!.Scheme);
        Assert.Equal("dashboard.uptimerobot.com", u.Host);
    }
}

public class SecurityTests
{
    private const string Key = "u1234567-0123456789abcdef0123456789abcdef";

    [Test]
    public void Redactor_RemovesRegisteredKeyAndBearerTokens()
    {
        var r = new SecretRedactor();
        r.RegisterSecret("my-custom-key-123456");
        var output = r.Redact("key=my-custom-key-123456 header=Bearer abc.def-ghi and " + Key);
        Assert.DoesNotContain("my-custom-key-123456", output);
        Assert.DoesNotContain("abc.def-ghi", output);
        Assert.DoesNotContain(Key, output);
        Assert.Contains("[REDACTED]", output);
    }

    [Test]
    public void FileLogger_NeverWritesTheKey()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mist-logs-" + Guid.NewGuid().ToString("N"));
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(Key);
        var log = new FileLogger(dir, redactor);
        log.Info("Api", $"Testing with {Key}");
        log.Error("Api", "Failed", new InvalidOperationException($"Authorization: Bearer {Key}"));

        var text = File.ReadAllText(log.CurrentFilePath);
        Assert.DoesNotContain(Key, text);
        Assert.Contains("[Info] [Api]", text);
        Assert.Contains("[Error] [Api]", text);
    }

    [Test]
    public void ApiKeyValidator_RejectsObviousMistakes()
    {
        Assert.False(ApiKeyValidator.IsPlausible("", out _));
        Assert.False(ApiKeyValidator.IsPlausible("short", out _));
        Assert.False(ApiKeyValidator.IsPlausible("has space inside key", out _));
        Assert.False(ApiKeyValidator.IsPlausible("line\nbreak-0123456789", out _));
        Assert.True(ApiKeyValidator.IsPlausible("  " + Key + "  ", out _));
        Assert.Equal(Key, ApiKeyValidator.Normalize("  " + Key + "\t"));
    }

    [Test]
    public void CredentialStore_SaveReadDelete()
    {
        ICredentialStore store = new InMemoryCredentialStore();
        Assert.Null(store.ReadApiKey());
        store.SaveApiKey(" " + Key + " ");
        Assert.Equal(Key, store.ReadApiKey());
        store.DeleteApiKey();
        Assert.Null(store.ReadApiKey());
        Assert.Throws<ArgumentException>(() => store.SaveApiKey("bad key"));
    }
}
