namespace MistSiteMonitor.Core.Security;

/// <summary>
/// Where the UptimeRobot API key is kept. On Windows the app uses Windows
/// Credential Manager; the key is never written to settings files or logs.
/// </summary>
public interface ICredentialStore
{
    string? ReadApiKey();
    void SaveApiKey(string apiKey);
    void DeleteApiKey();
}

/// <summary>Used by tests only.</summary>
public sealed class InMemoryCredentialStore : ICredentialStore
{
    private string? _key;
    public string? ReadApiKey() => _key;
    public void SaveApiKey(string apiKey) => _key = ApiKeyValidator.Normalize(apiKey);
    public void DeleteApiKey() => _key = null;
}

public static class ApiKeyValidator
{
    public const int MinLength = 10;
    public const int MaxLength = 256;

    /// <summary>Basic shape check before contacting UptimeRobot (the real test is the API call).</summary>
    public static bool IsPlausible(string? key, out string? problem)
    {
        problem = null;
        var k = key?.Trim() ?? "";
        if (k.Length == 0) problem = "Enter your UptimeRobot API key.";
        else if (k.Length < MinLength) problem = "That key looks too short. Copy the whole key from UptimeRobot.";
        else if (k.Length > MaxLength) problem = "That key looks too long.";
        else if (k.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) problem = "The key should not contain spaces or line breaks.";
        return problem is null;
    }

    public static string Normalize(string key)
    {
        if (!IsPlausible(key, out var problem)) throw new ArgumentException(problem, nameof(key));
        return key.Trim();
    }
}
