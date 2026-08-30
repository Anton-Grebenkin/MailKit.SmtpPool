using MailKit.Security;

namespace MailKit.SmtpPool;

/// <summary>
/// Configuration for <see cref="SmtpConnectionPool"/>.
/// </summary>
public sealed class SmtpPoolOptions
{
    /// <summary>
    /// Configuration section name: <c>SmtpPool</c>.
    /// </summary>
    public const string SectionName = "SmtpPool";

    /// <summary>
    /// SMTP server host name.
    /// </summary>
    public required string Host { get; set; }

    /// <summary>
    /// SMTP server port. Typical values: 25, 465, 587.
    /// </summary>
    public required int Port { get; set; }

    /// <summary>
    /// Optional SMTP username. When both <see cref="UserName"/> and <see cref="Password"/>
    /// are set, the default connector authenticates after connect.
    /// </summary>
    public string? UserName { get; set; }

    /// <summary>
    /// Optional SMTP password.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// TLS/SSL mode passed to MailKit <c>ConnectAsync</c>. Defaults to <see cref="SecureSocketOptions.Auto"/>.
    /// </summary>
    public SecureSocketOptions SecureSocketOptions { get; set; } = SecureSocketOptions.Auto;

    /// <summary>
    /// Maximum number of concurrent in-use connections. Defaults to 20.
    /// </summary>
    public int MaxPoolSize { get; set; } = 20;

    /// <summary>
    /// Absolute lifetime of a pooled connection from creation. Expired connections are discarded. Defaults to 10 minutes.
    /// </summary>
    public TimeSpan ConnectionLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Maximum time a connection may remain idle in the pool before eviction. Defaults to 2 minutes.
    /// </summary>
    public TimeSpan MaxIdleTime { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How often the background eviction pass runs. Defaults to 30 seconds.
    /// </summary>
    public TimeSpan EvictionInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Maximum time to wait for a free pool slot. Defaults to 2 seconds.
    /// </summary>
    public TimeSpan AcquireTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Timeout for the SMTP NOOP health check before reusing an idle connection. Defaults to 3 seconds.
    /// </summary>
    public TimeSpan PingTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Value assigned to <c>SmtpClient.Timeout</c> (milliseconds) for send/IO operations. Defaults to 5 seconds.
    /// </summary>
    public TimeSpan SmtpTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Whether username/password authentication should be performed by the default connector.
    /// </summary>
    public bool NeedsAuthentication =>
        !string.IsNullOrWhiteSpace(UserName) && !string.IsNullOrWhiteSpace(Password);

    /// <summary>
    /// Validates option values. Throws <see cref="ArgumentOutOfRangeException"/> or <see cref="ArgumentException"/> on failure.
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
            throw new ArgumentException("Host is required.", nameof(Host));

        if (Port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Port), Port, "Port must be between 1 and 65535.");

        if (MaxPoolSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxPoolSize), MaxPoolSize, "MaxPoolSize must be greater than zero.");

        if (ConnectionLifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ConnectionLifetime), ConnectionLifetime, "ConnectionLifetime must be positive.");

        if (MaxIdleTime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MaxIdleTime), MaxIdleTime, "MaxIdleTime must be positive.");

        if (EvictionInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(EvictionInterval), EvictionInterval, "EvictionInterval must be positive.");

        if (AcquireTimeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(AcquireTimeout), AcquireTimeout, "AcquireTimeout must be non-negative.");

        if (PingTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(PingTimeout), PingTimeout, "PingTimeout must be positive.");

        if (SmtpTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(SmtpTimeout), SmtpTimeout, "SmtpTimeout must be positive.");

        if (SmtpTimeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(SmtpTimeout), SmtpTimeout, "SmtpTimeout must fit into SmtpClient.Timeout (milliseconds as Int32).");
    }

    /// <summary>
    /// Creates a snapshot so later mutation of the original options object cannot change a live pool.
    /// </summary>
    internal SmtpPoolOptions Clone() => new()
    {
        Host = Host,
        Port = Port,
        UserName = UserName,
        Password = Password,
        SecureSocketOptions = SecureSocketOptions,
        MaxPoolSize = MaxPoolSize,
        ConnectionLifetime = ConnectionLifetime,
        MaxIdleTime = MaxIdleTime,
        EvictionInterval = EvictionInterval,
        AcquireTimeout = AcquireTimeout,
        PingTimeout = PingTimeout,
        SmtpTimeout = SmtpTimeout,
    };
}
