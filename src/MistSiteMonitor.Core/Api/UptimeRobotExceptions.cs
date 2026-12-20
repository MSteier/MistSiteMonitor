namespace MistSiteMonitor.Core.Api;

/// <summary>Base class for every error the UptimeRobot client can raise.</summary>
public class UptimeRobotException : Exception
{
    public UptimeRobotException(string message, Exception? inner = null) : base(message, inner) { }

    /// <summary>HTTP status code, when the error came from an HTTP response.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>UptimeRobot's stable error code (e.g. "000-012"), when provided.</summary>
    public string? ErrorCode { get; init; }
}

/// <summary>401/403: the API key is wrong, deleted, or lacks permission.</summary>
public sealed class UptimeRobotAuthException : UptimeRobotException
{
    public UptimeRobotAuthException(string message) : base(message) { }
}

/// <summary>429: too many requests. <see cref="RetryAfter"/> says how long to wait.</summary>
public sealed class UptimeRobotRateLimitException : UptimeRobotException
{
    public UptimeRobotRateLimitException(string message, TimeSpan retryAfter) : base(message)
    {
        RetryAfter = retryAfter;
    }

    public TimeSpan RetryAfter { get; }
}

/// <summary>Network failure or a 5xx from UptimeRobot.</summary>
public class UptimeRobotUnavailableException : UptimeRobotException
{
    public UptimeRobotUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>UptimeRobot did not answer in time.</summary>
public sealed class UptimeRobotTimeoutException : UptimeRobotUnavailableException
{
    public UptimeRobotTimeoutException(string message) : base(message) { }
}

/// <summary>A response arrived but was not in the documented format.</summary>
public sealed class UptimeRobotResponseException : UptimeRobotException
{
    public UptimeRobotResponseException(string message, Exception? inner = null) : base(message, inner) { }
}
