namespace MailKit.SmtpPool;

/// <summary>
/// Thrown when a connection could not be acquired from the pool within <see cref="SmtpPoolOptions.AcquireTimeout"/>.
/// </summary>
public sealed class SmtpPoolAcquireTimeoutException : TimeoutException
{
    /// <summary>
    /// Creates the exception with a descriptive message.
    /// </summary>
    public SmtpPoolAcquireTimeoutException(TimeSpan acquireTimeout, int maxPoolSize)
        : base(
            $"Failed to acquire an SMTP connection from the pool within {acquireTimeout.TotalSeconds:0.###}s. " +
            $"All {maxPoolSize} pool slots are in use.")
    {
        AcquireTimeout = acquireTimeout;
        MaxPoolSize = maxPoolSize;
    }

    /// <summary>
    /// The acquire timeout that elapsed.
    /// </summary>
    public TimeSpan AcquireTimeout { get; }

    /// <summary>
    /// Configured maximum pool size.
    /// </summary>
    public int MaxPoolSize { get; }
}
