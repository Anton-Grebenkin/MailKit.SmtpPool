using MailKit.Net.Smtp;

namespace MailKit.SmtpPool;

/// <summary>
/// A checked-out SMTP connection. Dispose to return it to the pool,
/// or call <see cref="Destroy"/> before dispose to discard a broken connection.
/// </summary>
/// <remarks>
/// Preferred usage:
/// <code>
/// await using var lease = await pool.AcquireAsync(ct);
/// await lease.Client.SendAsync(message, ct);
/// </code>
/// On send failure, call <c>lease.Destroy()</c> so the connection is not reused.
/// </remarks>
public sealed class SmtpPoolLease : IAsyncDisposable
{
    private readonly SmtpConnectionPool _pool;
    private readonly PooledSmtpConnection _connection;
    private int _state; // 0 = active, 1 = returned, 2 = destroyed

    internal SmtpPoolLease(SmtpConnectionPool pool, PooledSmtpConnection connection)
    {
        _pool = pool;
        _connection = connection;
    }

    /// <summary>
    /// The pooled connection metadata.
    /// </summary>
    public PooledSmtpConnection Connection => _connection;

    /// <summary>
    /// The MailKit <see cref="SmtpClient"/>. Not thread-safe.
    /// </summary>
    public SmtpClient Client => _connection.Client;

    /// <summary>
    /// Whether this lease is still active (not returned and not marked for destroy).
    /// </summary>
    public bool IsActive => Volatile.Read(ref _state) == 0;

    /// <summary>
    /// Marks the connection as broken. The next <see cref="DisposeAsync"/> will discard it
    /// instead of returning it to the idle pool.
    /// </summary>
    public void Destroy() => Interlocked.CompareExchange(ref _state, 2, 0);

    /// <summary>
    /// Returns the connection to the pool, or discards it if <see cref="Destroy"/> was called.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        var previous = Interlocked.CompareExchange(ref _state, 1, 0);

        if (previous == 1)
            return;

        if (previous == 2)
        {
            await _pool.DiscardAsync(_connection).ConfigureAwait(false);
            return;
        }

        _pool.Release(_connection);
    }
}
