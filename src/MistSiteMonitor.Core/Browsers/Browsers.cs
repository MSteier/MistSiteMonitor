using System.Diagnostics.CodeAnalysis;

namespace MistSiteMonitor.Core.Browsers;

public static class AppLinks
{
    public const string UptimeRobotDashboard = "https://dashboard.uptimerobot.com/";
    public const string UptimeRobotApiSettings = "https://dashboard.uptimerobot.com/integrations";
}

/// <summary>Only lets real web addresses (http/https with a host) be opened.</summary>
public static class UrlGuard
{
    public static bool TryGetWebUrl(string? candidate, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        if (!Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp) return false;
        if (string.IsNullOrEmpty(parsed.Host)) return false;
        uri = parsed;
        return true;
    }
}

/// <summary>
/// Finds chrome.exe. Checks Windows' "App Paths" registration first, then the
/// standard install folders. Never falls back to a different browser.
/// The registry and file system are passed in so this can be tested anywhere.
/// </summary>
public sealed class ChromeLocator
{
    private static readonly string[] InstallRootVariables = { "ProgramFiles", "ProgramW6432", "ProgramFiles(x86)", "LocalAppData" };

    private readonly Func<IEnumerable<string?>> _registryCandidates;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly Func<string, bool> _fileExists;

    public ChromeLocator(Func<IEnumerable<string?>> registryCandidates, Func<string, string?> getEnvironmentVariable,
        Func<string, bool> fileExists)
    {
        _registryCandidates = registryCandidates;
        _getEnvironmentVariable = getEnvironmentVariable;
        _fileExists = fileExists;
    }

    public string? FindChrome()
    {
        foreach (var candidate in _registryCandidates())
        {
            var path = CleanExecutablePath(candidate);
            if (path is not null && path.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase) && _fileExists(path))
                return path;
        }

        foreach (var variable in InstallRootVariables)
        {
            var root = _getEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(root)) continue;
            var path = Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
            if (_fileExists(path)) return path;
        }

        return null;
    }

    /// <summary>Strips quotes and any trailing arguments from a registry value.</summary>
    internal static string? CleanExecutablePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }
        var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? text[..(exe + 4)] : text;
    }
}

/// <summary>Builds the exact command used to open a site in Chrome (URL passed as one argument, never via a shell).</summary>
public static class ChromeLaunchPlan
{
    public static (string FileName, IReadOnlyList<string> Arguments) Build(string chromePath, Uri url)
    {
        if (string.IsNullOrWhiteSpace(chromePath)) throw new ArgumentException("Chrome path required.", nameof(chromePath));
        if (!UrlGuard.TryGetWebUrl(url?.AbsoluteUri, out var safe))
            throw new ArgumentException("Only http/https addresses can be opened.", nameof(url));
        return (chromePath, new[] { safe.AbsoluteUri });
    }
}
