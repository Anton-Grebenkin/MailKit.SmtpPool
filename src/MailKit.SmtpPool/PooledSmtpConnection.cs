using MailKit.Net.Smtp;

namespace MailKit.SmtpPool;

/// <summary>
/// Wrapper around a pooled <see cref="SmtpClient"/> tracking lifetime metadata.
/// Prefer acquiring via <see cref="SmtpConnectionPool.AcquireAsync"/> which returns an <see cref="SmtpPoolLease"/>.
/// </summary>
public sealed class PooledSmtpConnection : IAsyncDisposable
{
    private readonly SmtpClient _client;
    private int _disposed;

    internal PooledSmtpConnection(SmtpClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        CreatedAtUtc = DateTime.UtcNow;
        TouchLastUsed();
    }

    /// <summary>
    /// Underlying MailKit client. Not thread-safe — use only while the lease is held.
    /// </summary>
    public SmtpClient Client => _client;

    /// <summary>
    /// Unique identifier for diagnostics.
    /// </summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>
    /// UTC time when the connection was created.
    /// </summary>
    public DateTime CreatedAtUtc { get; }

    /// <summary>
    /// UTC time when the connection was last acquired or released.
    /// </summary>
    public DateTime LastUsedAtUtc { get; private set; }

    /// <summary>
    /// Whether the underlying client reports as connected and this wrapper is not disposed.
    /// Prefer pool health checks for reuse decisions — this mirrors MailKit's local flag only.
    /// </summary>
    public bool IsConnected => !IsDisposed && _client.IsConnected;

    /// <summary>
    /// Whether <see cref="DisposeAsync"/> has completed.
    /// </summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) == 1;

    internal void TouchLastUsed() => LastUsedAtUtc = DateTime.UtcNow;

    internal bool IsExpired(TimeSpan lifetime) =>
        DateTime.UtcNow - CreatedAtUtc >= lifetime;

    internal bool IsIdle(TimeSpan maxIdleTime) =>
        DateTime.UtcNow - LastUsedAtUtc >= maxIdleTime;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
            return;

        try
        {
            if (_client.IsConnected)
                await _client.DisconnectAsync(quit: true).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort disconnect on dispose.
        }
        finally
        {
            _client.Dispose();
        }
    }
}
