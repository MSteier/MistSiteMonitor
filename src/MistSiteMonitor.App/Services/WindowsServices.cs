using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using MistSiteMonitor.Core.Browsers;
using MistSiteMonitor.Core.Logging;
using MistSiteMonitor.Core.Settings;

namespace MistSiteMonitor.App.Services;

/// <summary>Opens a monitored site in Google Chrome (never another browser).</summary>
public sealed class ChromeLauncher
{
    private const string AppPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
    private readonly IAppLogger _log;

    public ChromeLauncher(IAppLogger log) => _log = log;

    public bool TryLaunch(string? url, out string? error)
    {
        if (!UrlGuard.TryGetWebUrl(url, out var uri))
        {
            error = "This monitor does not have a web address that can be opened in a browser.";
            return false;
        }

        var chrome = new ChromeLocator(RegistryCandidates, Environment.GetEnvironmentVariable, File.Exists).FindChrome();
        if (chrome is null)
        {
            error = "Google Chrome could not be found on this PC.\n\nInstall Chrome from google.com/chrome, " +
                    "or open this address yourself:\n" + uri.AbsoluteUri;
            _log.Warn("Chrome", "Chrome executable not found.");
            return false;
        }

        var (file, arguments) = ChromeLaunchPlan.Build(chrome, uri);
        var start = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start);
            _log.Info("Chrome", $"Opened {uri.Host} in Chrome.");
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            _log.Warn("Chrome", "Chrome failed to start.", ex);
            error = "Chrome could not be started: " + ex.Message;
            return false;
        }
    }

    private static IEnumerable<string?> RegistryCandidates()
    {
        yield return ReadDefault(RegistryHive.CurrentUser, RegistryView.Default);
        yield return ReadDefault(RegistryHive.LocalMachine, RegistryView.Registry64);
        yield return ReadDefault(RegistryHive.LocalMachine, RegistryView.Registry32);
    }

    private static string? ReadDefault(RegistryHive hive, RegistryView view)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(AppPathsKey);
            return key?.GetValue(null) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>Opens addresses in the user's default browser.</summary>
public static class ShellLauncher
{
    public static bool TryOpen(string url, IAppLogger log, out string? error)
    {
        if (!UrlGuard.TryGetWebUrl(url, out var uri))
        {
            error = "Invalid address.";
            return false;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            log.Warn("Shell", "Could not open the default browser.", ex);
            error = "Your default browser could not be opened: " + ex.Message;
            return false;
        }
    }

    public static void OpenFolder(string folder, IAppLogger log)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var process = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            log.Warn("Shell", "Could not open folder.", ex);
        }
    }
}

/// <summary>"Start with Windows": a value under HKCU\...\Run (per user, no admin needed).</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MistSiteMonitor";

    public static void Apply(bool enabled, IAppLogger log)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(ValueName, $"\"{exe}\" --startup", RegistryValueKind.String);
            }
            else if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log.Warn("Startup", "Could not update the Windows startup setting.", ex);
        }
    }
}

/// <summary>Switches between the dark and light colour dictionaries at runtime.</summary>
public static class ThemeManager
{
    public static void Apply(AppTheme theme)
    {
        var app = Application.Current;
        if (app is null) return;

        var name = theme == AppTheme.Light ? "Light.xaml" : "Dark.xaml";
        var replacement = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/MistSiteMonitor;component/Themes/{name}", UriKind.Absolute),
        };

        var dictionaries = app.Resources.MergedDictionaries;
        var existing = dictionaries.FirstOrDefault(d => d.Source is not null &&
            (d.Source.OriginalString.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase)));
        if (existing is not null) dictionaries[dictionaries.IndexOf(existing)] = replacement;
        else dictionaries.Insert(0, replacement);

        // Windows 11 Fluent styling for standard controls (checkboxes, combo boxes, scroll bars).
        try
        {
#pragma warning disable WPF0001
            app.ThemeMode = theme == AppTheme.Light ? ThemeMode.Light : ThemeMode.Dark;
#pragma warning restore WPF0001
        }
        catch (Exception)
        {
            // Older Windows builds: fall back to classic control styling.
        }
    }
}
