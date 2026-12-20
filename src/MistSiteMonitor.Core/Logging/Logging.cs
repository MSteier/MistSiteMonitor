using System.Text;
using System.Text.RegularExpressions;

namespace MistSiteMonitor.Core.Logging;

public enum LogLevel { Debug, Info, Warning, Error }

/// <summary>Minimal structured logger used across the app.</summary>
public interface IAppLogger
{
    void Log(LogLevel level, string category, string message, Exception? exception = null);
}

public static class AppLoggerExtensions
{
    public static void Debug(this IAppLogger log, string category, string message) => log.Log(LogLevel.Debug, category, message);
    public static void Info(this IAppLogger log, string category, string message) => log.Log(LogLevel.Info, category, message);
    public static void Warn(this IAppLogger log, string category, string message, Exception? ex = null) => log.Log(LogLevel.Warning, category, message, ex);
    public static void Error(this IAppLogger log, string category, string message, Exception? ex = null) => log.Log(LogLevel.Error, category, message, ex);
}

public sealed class NullLogger : IAppLogger
{
    public static readonly NullLogger Instance = new();
    public void Log(LogLevel level, string category, string message, Exception? exception = null) { }
}

/// <summary>
/// Removes secrets (the API key, bearer tokens, key-shaped strings) from any text
/// before it is written to a log. Every log line passes through this.
/// </summary>
public sealed class SecretRedactor
{
    private const string Mask = "[REDACTED]";

    private static readonly Regex BearerPattern = new(
        @"Bearer\s+[A-Za-z0-9\-\._~\+/=]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // UptimeRobot keys look like "u1234567-0123abcd..." / "m123-..." / "ur123_...".
    private static readonly Regex KeyShapedPattern = new(
        @"\b(?:u|m|ur)\d+[-_][A-Za-z0-9]{16,}\b", RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly List<string> _secrets = new();

    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Trim().Length < 4) return;
        lock (_gate)
        {
            var s = secret.Trim();
            if (!_secrets.Contains(s)) _secrets.Add(s);
        }
    }

    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var result = BearerPattern.Replace(text, "Bearer " + Mask);
        lock (_gate)
        {
            foreach (var secret in _secrets)
                result = result.Replace(secret, Mask, StringComparison.Ordinal);
        }
        return KeyShapedPattern.Replace(result, Mask);
    }
}

/// <summary>
/// Writes one redacted line per event to a daily log file:
/// 2026-12-20T05:00:00.0000000+00:00 [Info] [Api] message
/// Old files are deleted after <c>retainDays</c>. Logging never throws.
/// </summary>
public sealed class FileLogger : IAppLogger
{
    private readonly string _directory;
    private readonly SecretRedactor _redactor;
    private readonly LogLevel _minimum;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();

    public FileLogger(string directory, SecretRedactor redactor, LogLevel minimum = LogLevel.Info,
        int retainDays = 7, Func<DateTimeOffset>? now = null)
    {
        _directory = directory;
        _redactor = redactor;
        _minimum = minimum;
        _now = now ?? (() => DateTimeOffset.Now);
        try
        {
            Directory.CreateDirectory(_directory);
            CleanUp(retainDays);
        }
        catch
        {
            // A logger must never crash the app.
        }
    }

    public string CurrentFilePath => Path.Combine(_directory, $"mist-site-monitor-{_now():yyyyMMdd}.log");

    public void Log(LogLevel level, string category, string message, Exception? exception = null)
    {
        if (level < _minimum) return;
        var sb = new StringBuilder();
        sb.Append(_now().ToString("O")).Append(" [").Append(level).Append("] [").Append(category).Append("] ")
          .Append(_redactor.Redact(message));
        if (exception is not null)
        {
            sb.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(_redactor.Redact(exception.Message));
            if (level >= LogLevel.Error && exception.StackTrace is not null)
                sb.AppendLine().Append(_redactor.Redact(exception.StackTrace));
        }
        sb.AppendLine();
        try
        {
            lock (_gate) File.AppendAllText(CurrentFilePath, sb.ToString());
        }
        catch
        {
            // Disk full / locked file: drop the line rather than crash.
        }
    }

    private void CleanUp(int retainDays)
    {
        var cutoff = _now().AddDays(-retainDays).UtcDateTime;
        foreach (var file in Directory.EnumerateFiles(_directory, "mist-site-monitor-*.log"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
            }
            catch
            {
                // ignore
            }
        }
    }
}
