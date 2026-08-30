using System.Diagnostics;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MailKit.SmtpPool;

/// <summary>
/// Thread-safe pool of reusable MailKit <c>SmtpClient</c> connections.
/// </summary>
/// <remarks>
/// <para>
/// <c>SmtpClient</c> is not thread-safe. Each leased connection must be used by a single
/// caller at a time. Prefer the lease API:
/// </para>
/// <code>
/// await using var lease = await pool.AcquireAsync(ct);
/// await lease.Client.SendAsync(message, ct);
/// </code>
/// <para>
/// On failure, call <see cref="SmtpPoolLease.Destroy"/> before disposing the lease
/// so the broken connection is not returned to the idle queue.
/// </para>
/// </remarks>
public sealed class SmtpConnectionPool : IAsyncDisposable, IDisposable
{
    private readonly SmtpPoolOptions _options;
    private readonly ISmtpClientConnector _connector;
    private readonly ISmtpConnectionHealthCheck _healthCheck;
    private readonly ILogger _logger;
    private readonly object _sync = new();
    private readonly Queue<PooledSmtpConnection> _idle = new();
    private readonly SemaphoreSlim _semaphore;
    private readonly Timer _evictionTimer;
    private readonly IDisposable _metricsSubscription;
    private int _disposed;

    /// <summary>
    /// Creates a pool with the given options and the default connector.
    /// </summary>
    public SmtpConnectionPool(SmtpPoolOptions options, ILogger<SmtpConnectionPool>? logger = null)
        : this(options, new DefaultSmtpClientConnector(options), new SmtpNoOpHealthCheck(), logger)
    {
    }

    /// <summary>
    /// Creates a pool from <see cref="IOptions{TOptions}"/> using the default connector.
    /// </summary>
    public SmtpConnectionPool(IOptions<SmtpPoolOptions> options, ILogger<SmtpConnectionPool>? logger = null)
        : this(options?.Value ?? throw new ArgumentNullException(nameof(options)), logger)
    {
    }

    /// <summary>
    /// Creates a pool with a custom connector (e.g. OAuth2 authentication).
    /// </summary>
    public SmtpConnectionPool(
        SmtpPoolOptions options,
        ISmtpClientConnector connector,
        ILogger<SmtpConnectionPool>? logger = null)
        : this(options, connector, new SmtpNoOpHealthCheck(), logger)
    {
    }

    /// <summary>
    /// Creates a pool with a custom connector and health check.
    /// </summary>
    public SmtpConnectionPool(
        SmtpPoolOptions options,
        ISmtpClientConnector connector,
        ISmtpConnectionHealthCheck healthCheck,
        ILogger<SmtpConnectionPool>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(healthCheck);

        options.Validate();
        _options = options.Clone();
        _connector = connector;
        _healthCheck = healthCheck;
        _logger = logger ?? NullLogger<SmtpConnectionPool>.Instance;
        _semaphore = new SemaphoreSlim(_options.MaxPoolSize, _options.MaxPoolSize);

        _evictionTimer = new Timer(
            static state => ((SmtpConnectionPool)state!).EvictStaleConnections(),
            this,
            _options.EvictionInterval,
            _options.EvictionInterval);

        _metricsSubscription = SmtpPoolMetrics.RegisterGauges(
            getIdleCount: () => IdleCount,
            getInUseCount: () => InUseCount);

        _logger.LogInformation(
            "SMTP connection pool created. Host={Host}:{Port}, MaxPoolSize={MaxPoolSize}, Lifetime={Lifetime}, MaxIdle={MaxIdle}, Eviction={Eviction}",
            _options.Host,
            _options.Port,
            _options.MaxPoolSize,
            _options.ConnectionLifetime,
            _options.MaxIdleTime,
            _options.EvictionInterval);
    }

    /// <summary>
    /// DI-friendly constructor.
    /// </summary>
    public SmtpConnectionPool(
        IOptions<SmtpPoolOptions> options,
        ISmtpClientConnector connector,
        ISmtpConnectionHealthCheck healthCheck,
        ILogger<SmtpConnectionPool> logger)
        : this(
            options?.Value ?? throw new ArgumentNullException(nameof(options)),
            connector ?? throw new ArgumentNullException(nameof(connector)),
            healthCheck ?? throw new ArgumentNullException(nameof(healthCheck)),
            logger)
    {
    }

    /// <summary>
    /// Number of connections currently waiting in the idle queue.
    /// </summary>
    public int IdleCount
    {
        get
        {
            lock (_sync)
                return _idle.Count;
        }
    }

    /// <summary>
    /// Number of pool slots currently taken (leased or being acquired).
    /// </summary>
    public int InUseCount
    {
        get
        {
            try
            {
                return _options.MaxPoolSize - _semaphore.CurrentCount;
            }
            catch (ObjectDisposedException)
            {
                return 0;
            }
        }
    }

    /// <summary>
    /// Acquires a connection lease. Dispose the lease to return the connection;
    /// call <see cref="SmtpPoolLease.Destroy"/> first if the connection is broken.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    /// <exception cref="SmtpPoolAcquireTimeoutException">No slot became available within <see cref="SmtpPoolOptions.AcquireTimeout"/>.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled <paramref name="cancellationToken"/>.</exception>
    public async Task<SmtpPoolLease> AcquireAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var sw = Stopwatch.StartNew();
        var acquired = await _semaphore.WaitAsync(_options.AcquireTimeout, cancellationToken).ConfigureAwait(false);
        sw.Stop();

        if (!acquired)
        {
            SmtpPoolMetrics.AcquireTimeouts.Add(1);
            throw new SmtpPoolAcquireTimeoutException(_options.AcquireTimeout, _options.MaxPoolSize);
        }

        SmtpPoolMetrics.AcquireDuration.Record(sw.Elapsed.TotalMilliseconds);

        PooledSmtpConnection? created = null;
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            while (TryDequeueIdle(out var pooled))
            {
                if (pooled.IsExpired(_options.ConnectionLifetime))
                {
                    SmtpPoolMetrics.RecordDiscard("ttl_expired");
                    await DisposeQuietlyAsync(pooled).ConfigureAwait(false);
                    continue;
                }

                if (!_healthCheck.IsConnected(pooled.Client))
                {
                    SmtpPoolMetrics.RecordDiscard("disconnected");
                    await DisposeQuietlyAsync(pooled).ConfigureAwait(false);
                    continue;
                }

                bool pingOk;
                try
                {
                    pingOk = await _healthCheck
                        .PingAsync(pooled.Client, _options.PingTimeout, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    ReturnToIdleOrDispose(pooled);
                    throw;
                }

                if (!pingOk)
                {
                    SmtpPoolMetrics.PingFailures.Add(1);
                    SmtpPoolMetrics.RecordDiscard("ping_failed");
                    await DisposeQuietlyAsync(pooled).ConfigureAwait(false);
                    continue;
                }

                SmtpPoolMetrics.ConnectionsReused.Add(1);
                pooled.TouchLastUsed();
                return new SmtpPoolLease(this, pooled);
            }

            created = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
            SmtpPoolMetrics.ConnectionsCreated.Add(1);
            var lease = new SmtpPoolLease(this, created);
            created = null;
            return lease;
        }
        catch
        {
            if (created is not null)
                await DisposeQuietlyAsync(created).ConfigureAwait(false);

            ReleaseSlot();
            throw;
        }
    }

    /// <summary>
    /// Acquires a lease, runs <paramref name="action"/>, and returns the connection to the pool.
    /// On exception the connection is discarded.
    /// </summary>
    public async Task UseAsync(Func<SmtpClient, CancellationToken, Task> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        await using var lease = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action(lease.Client, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lease.Destroy();
            throw;
        }
    }

    /// <summary>
    /// Acquires a lease, runs <paramref name="action"/>, and returns the connection to the pool.
    /// On exception the connection is discarded.
    /// </summary>
    public async Task<T> UseAsync<T>(Func<SmtpClient, CancellationToken, Task<T>> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        await using var lease = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action(lease.Client, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lease.Destroy();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _logger.LogInformation("Shutting down SMTP connection pool...");

        await _evictionTimer.DisposeAsync().ConfigureAwait(false);
        _metricsSubscription.Dispose();

        PooledSmtpConnection[] leftover;
        lock (_sync)
        {
            leftover = _idle.ToArray();
            _idle.Clear();
        }

        foreach (var pooled in leftover)
            await DisposeQuietlyAsync(pooled).ConfigureAwait(false);

        _semaphore.Dispose();

        _logger.LogInformation("SMTP connection pool shut down.");
    }

    internal void Release(PooledSmtpConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (TryReturnToIdle(connection, out var discardReason))
        {
            ReleaseSlot();
            _logger.LogDebug("Connection {ConnectionId} released back to pool.", connection.Id);
            return;
        }

        SmtpPoolMetrics.RecordDiscard(discardReason);
        _ = DiscardCoreAsync(connection, releaseSlot: true);
    }

    internal Task DiscardAsync(PooledSmtpConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        SmtpPoolMetrics.RecordDiscard("unhealthy_release");
        return DiscardCoreAsync(connection, releaseSlot: true);
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) == 1;

    private async Task<PooledSmtpConnection> CreateConnectionAsync(CancellationToken cancellationToken)
    {
        var client = await _connector.ConnectAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("ISmtpClientConnector.ConnectAsync returned null.");

        return new PooledSmtpConnection(client);
    }

    private bool TryDequeueIdle(out PooledSmtpConnection connection)
    {
        lock (_sync)
            return _idle.TryDequeue(out connection!);
    }

    private void ReturnToIdleOrDispose(PooledSmtpConnection connection)
    {
        if (!TryReturnToIdle(connection, out _))
            _ = DisposeQuietlyAsync(connection);
    }

    private bool TryReturnToIdle(PooledSmtpConnection connection, out string discardReason)
    {
        lock (_sync)
        {
            if (IsDisposed)
            {
                discardReason = "pool_disposed";
                return false;
            }

            if (connection.IsDisposed)
            {
                discardReason = "already_disposed";
                return false;
            }

            if (connection.IsExpired(_options.ConnectionLifetime))
            {
                discardReason = "ttl_expired";
                return false;
            }

            if (!_healthCheck.IsConnected(connection.Client))
            {
                discardReason = "disconnected";
                return false;
            }

            connection.TouchLastUsed();
            _idle.Enqueue(connection);
            discardReason = string.Empty;
            return true;
        }
    }

    private async Task DiscardCoreAsync(PooledSmtpConnection connection, bool releaseSlot)
    {
        _logger.LogDebug("Discarding connection {ConnectionId}.", connection.Id);
        await DisposeQuietlyAsync(connection).ConfigureAwait(false);
        if (releaseSlot)
            ReleaseSlot();
    }

    private void EvictStaleConnections()
    {
        if (IsDisposed)
            return;

        if (!Monitor.TryEnter(_sync))
            return;

        List<PooledSmtpConnection>? evicted = null;
        try
        {
            var remaining = _idle.Count;
            for (var i = 0; i < remaining; i++)
            {
                var pooled = _idle.Dequeue();
                var shouldEvict =
                    pooled.IsExpired(_options.ConnectionLifetime) ||
                    pooled.IsIdle(_options.MaxIdleTime) ||
                    pooled.IsDisposed ||
                    !_healthCheck.IsConnected(pooled.Client);

                if (shouldEvict)
                {
                    evicted ??= [];
                    evicted.Add(pooled);
                }
                else
                {
                    _idle.Enqueue(pooled);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SMTP pool eviction pass failed.");
        }
        finally
        {
            Monitor.Exit(_sync);
        }

        if (evicted is not { Count: > 0 })
            return;

        SmtpPoolMetrics.Evictions.Add(evicted.Count);
        _logger.LogInformation("Eviction pass removed {Count} stale connection(s).", evicted.Count);

        foreach (var connection in evicted)
            _ = DisposeQuietlyAsync(connection);
    }

    private void ReleaseSlot()
    {
        try
        {
            if (!IsDisposed)
                _semaphore.Release();
        }
        catch (ObjectDisposedException)
        {
            // Pool is shutting down.
        }
        catch (SemaphoreFullException ex)
        {
            _logger.LogError(ex, "SMTP pool semaphore over-release detected.");
        }
    }

    private static async Task DisposeQuietlyAsync(PooledSmtpConnection connection)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Ignore dispose failures.
        }
    }
}
