using FluentAssertions;
using MailKit.Net.Smtp;
using MailKit.Security;
using NSubstitute;

namespace MailKit.SmtpPool.Tests;

public sealed class SmtpPoolOptionsTests
{
    [Fact]
    public void Validate_throws_when_host_missing()
    {
        var options = ValidOptions();
        options.Host = " ";

        var act = () => options.Validate();

        act.Should().Throw<ArgumentException>().WithParameterName("Host");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public void Validate_throws_when_port_invalid(int port)
    {
        var options = ValidOptions();
        options.Port = port;

        var act = () => options.Validate();

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("Port");
    }

    [Fact]
    public void Validate_throws_when_max_pool_size_invalid()
    {
        var options = ValidOptions();
        options.MaxPoolSize = 0;

        var act = () => options.Validate();

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxPoolSize");
    }

    [Fact]
    public void Validate_throws_when_smtp_timeout_exceeds_int_milliseconds()
    {
        var options = ValidOptions();
        options.SmtpTimeout = TimeSpan.FromMilliseconds((double)int.MaxValue + 1);

        var act = () => options.Validate();

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("SmtpTimeout");
    }

    [Fact]
    public void NeedsAuthentication_requires_both_credentials()
    {
        var options = ValidOptions();
        options.UserName = "user";
        options.Password = null;
        options.NeedsAuthentication.Should().BeFalse();

        options.Password = "secret";
        options.NeedsAuthentication.Should().BeTrue();
    }

    internal static SmtpPoolOptions ValidOptions() => new()
    {
        Host = "smtp.example.com",
        Port = 587,
        SecureSocketOptions = SecureSocketOptions.StartTls,
        MaxPoolSize = 2,
        ConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxIdleTime = TimeSpan.FromMinutes(2),
        EvictionInterval = TimeSpan.FromHours(1),
        AcquireTimeout = TimeSpan.FromMilliseconds(200),
        PingTimeout = TimeSpan.FromSeconds(1),
        SmtpTimeout = TimeSpan.FromSeconds(5),
    };
}

public sealed class SmtpConnectionPoolTests : IAsyncLifetime
{
    private readonly List<SmtpConnectionPool> _pools = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var pool in _pools)
            await pool.DisposeAsync();
        _pools.Clear();
    }

    [Fact]
    public async Task Acquire_creates_connection_via_connector()
    {
        var connector = CreateConnector();
        await using var pool = CreatePool(connector);

        await using var lease = await pool.AcquireAsync();

        lease.Client.Should().NotBeNull();
        pool.InUseCount.Should().Be(1);
        await connector.Received(1).ConnectAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Release_reuses_idle_connection()
    {
        var connector = CreateConnector();
        await using var pool = CreatePool(connector);

        var firstId = Guid.Empty;
        await using (var lease = await pool.AcquireAsync())
        {
            firstId = lease.Connection.Id;
        }

        pool.IdleCount.Should().Be(1);
        pool.InUseCount.Should().Be(0);

        await using var second = await pool.AcquireAsync();
        second.Connection.Id.Should().Be(firstId);
        await connector.Received(1).ConnectAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Destroy_discards_connection()
    {
        var connector = CreateConnector();
        await using var pool = CreatePool(connector);

        await using (var lease = await pool.AcquireAsync())
        {
            lease.Destroy();
        }

        pool.IdleCount.Should().Be(0);

        await using var next = await pool.AcquireAsync();
        await connector.Received(2).ConnectAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UseAsync_returns_connection_on_success()
    {
        var connector = CreateConnector();
        await using var pool = CreatePool(connector);

        await pool.UseAsync((client, _) =>
        {
            client.Should().NotBeNull();
            return Task.CompletedTask;
        });

        pool.IdleCount.Should().Be(1);
        pool.InUseCount.Should().Be(0);
    }

    [Fact]
    public async Task UseAsync_discards_connection_on_failure()
    {
        var connector = CreateConnector();
        await using var pool = CreatePool(connector);

        var act = () => pool.UseAsync((_, _) => throw new InvalidOperationException("boom"));

        await act.Should().ThrowAsync<InvalidOperationException>();
        pool.IdleCount.Should().Be(0);
    }

    [Fact]
    public async Task Acquire_times_out_when_pool_exhausted()
    {
        var connector = CreateConnector();
        var options = SmtpPoolOptionsTests.ValidOptions();
        options.MaxPoolSize = 1;
        options.AcquireTimeout = TimeSpan.FromMilliseconds(50);
        await using var pool = CreatePool(connector, options);

        await using var lease = await pool.AcquireAsync();

        var act = () => pool.AcquireAsync();
        await act.Should().ThrowAsync<SmtpPoolAcquireTimeoutException>();
    }

    [Fact]
    public async Task Eviction_does_not_over_release_semaphore()
    {
        var connector = CreateConnector();
        var options = SmtpPoolOptionsTests.ValidOptions();
        options.MaxPoolSize = 2;
        options.MaxIdleTime = TimeSpan.FromMilliseconds(1);
        options.EvictionInterval = TimeSpan.FromMilliseconds(30);
        await using var pool = CreatePool(connector, options);

        await using (var lease = await pool.AcquireAsync())
        {
            lease.Client.Should().NotBeNull();
        }

        pool.IdleCount.Should().Be(1);

        await WaitForAsync(() => pool.IdleCount == 0, TimeSpan.FromSeconds(2));

        await using var again = await pool.AcquireAsync();
        again.Client.Should().NotBeNull();
        pool.InUseCount.Should().Be(1);
    }

    [Fact]
    public async Task Cancel_before_wait_does_not_take_idle_connection()
    {
        var connector = CreateConnector();
        await using var pool = CreatePool(connector);

        await using (var lease = await pool.AcquireAsync())
        {
            lease.Client.Should().NotBeNull();
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => pool.AcquireAsync(cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        pool.IdleCount.Should().Be(1);
        pool.InUseCount.Should().Be(0);
        await connector.Received(1).ConnectAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cancel_during_ping_returns_connection_to_idle()
    {
        var connector = CreateConnector();
        var pingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var health = Substitute.For<ISmtpConnectionHealthCheck>();
        health.IsConnected(Arg.Any<SmtpClient>()).Returns(true);
        health.PingAsync(Arg.Any<SmtpClient>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                pingStarted.TrySetResult();
                var ct = call.Arg<CancellationToken>();
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            });

        await using var pool = CreatePool(connector, health: health);

        await using (var lease = await pool.AcquireAsync())
        {
            lease.Client.Should().NotBeNull();
        }

        using var cts = new CancellationTokenSource();
        var acquire = pool.AcquireAsync(cts.Token);
        await pingStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cts.Cancel();

        await FluentActions.Awaiting(() => acquire).Should().ThrowAsync<OperationCanceledException>();

        pool.IdleCount.Should().Be(1);
        pool.InUseCount.Should().Be(0);
        await connector.Received(1).ConnectAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failed_ping_discards_idle_connection()
    {
        var connector = CreateConnector();
        var health = Substitute.For<ISmtpConnectionHealthCheck>();
        health.IsConnected(Arg.Any<SmtpClient>()).Returns(true);
        health.PingAsync(Arg.Any<SmtpClient>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(false);

        await using var pool = CreatePool(connector, health: health);

        await using (var lease = await pool.AcquireAsync())
        {
            lease.Client.Should().NotBeNull();
        }

        await using var next = await pool.AcquireAsync();
        await connector.Received(2).ConnectAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Dispose_then_release_lease_does_not_leak_or_throw()
    {
        var connector = CreateConnector();
        var pool = CreatePool(connector);

        var lease = await pool.AcquireAsync();
        await pool.DisposeAsync();

        await lease.Invoking(l => l.DisposeAsync().AsTask()).Should().NotThrowAsync();
        pool.IdleCount.Should().Be(0);
    }

    [Fact]
    public async Task Double_dispose_lease_is_idempotent()
    {
        var connector = CreateConnector();
        await using var pool = CreatePool(connector);

        var lease = await pool.AcquireAsync();
        await lease.DisposeAsync();
        await lease.Invoking(l => l.DisposeAsync().AsTask()).Should().NotThrowAsync();

        pool.IdleCount.Should().Be(1);
        pool.InUseCount.Should().Be(0);
    }

    [Fact]
    public async Task Concurrent_acquire_respects_max_pool_size()
    {
        var connector = CreateConnector();
        var options = SmtpPoolOptionsTests.ValidOptions();
        options.MaxPoolSize = 3;
        options.AcquireTimeout = TimeSpan.FromSeconds(2);
        await using var pool = CreatePool(connector, options);

        var leases = new SmtpPoolLease[3];
        for (var i = 0; i < 3; i++)
            leases[i] = await pool.AcquireAsync();

        pool.InUseCount.Should().Be(3);

        var timedOut = () => pool.AcquireAsync();
        await timedOut.Should().ThrowAsync<SmtpPoolAcquireTimeoutException>();

        foreach (var lease in leases)
            await lease.DisposeAsync();
    }

    private SmtpConnectionPool CreatePool(
        ISmtpClientConnector connector,
        SmtpPoolOptions? options = null,
        ISmtpConnectionHealthCheck? health = null)
    {
        health ??= CreateHealthyCheck();

        var pool = new SmtpConnectionPool(
            options ?? SmtpPoolOptionsTests.ValidOptions(),
            connector,
            health);
        _pools.Add(pool);
        return pool;
    }

    private static ISmtpConnectionHealthCheck CreateHealthyCheck()
    {
        var health = Substitute.For<ISmtpConnectionHealthCheck>();
        health.IsConnected(Arg.Any<SmtpClient>()).Returns(true);
        health.PingAsync(Arg.Any<SmtpClient>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return health;
    }

    private static ISmtpClientConnector CreateConnector()
    {
        var connector = Substitute.For<ISmtpClientConnector>();
        connector.ConnectAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new SmtpClient()));
        return connector;
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < timeout)
        {
            if (condition())
                return;
            await Task.Delay(20);
        }

        condition().Should().BeTrue("condition should become true within timeout");
    }
}
