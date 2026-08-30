# MailKit.SmtpPool

**SMTP connection pool** for [MailKit](https://github.com/jstedfast/MailKit). Reuses authenticated `SmtpClient` connections to cut connect/TLS/auth overhead in high-throughput senders.

> MailKit does not ship pooling. `SmtpClient` is **not thread-safe** — this library leases one client at a time, validates it with `NOOP`, and returns it to an idle queue.

## Install

```bash
dotnet add package MailKit.SmtpPool
```

## Quick start

```csharp
await using var pool = new SmtpConnectionPool(new SmtpPoolOptions
{
    Host = "smtp.example.com",
    Port = 587,
    UserName = "user",
    Password = "secret",
    MaxPoolSize = 20,
});

await using var lease = await pool.AcquireAsync(ct);
await lease.Client.SendAsync(message, ct);
// dispose returns the connection to the pool
```

On failure, discard the connection so it is not reused:

```csharp
await using var lease = await pool.AcquireAsync(ct);
try
{
    await lease.Client.SendAsync(message, ct);
}
catch
{
    lease.Destroy();
    throw;
}
```

Or use the helper that does this automatically:

```csharp
await pool.UseAsync(async (client, token) =>
{
    await client.SendAsync(message, token);
}, ct);
```

## Dependency injection

```csharp
services.AddSmtpPool(options =>
{
    options.Host = "smtp.example.com";
    options.Port = 587;
    options.UserName = "user";
    options.Password = "secret";
    options.MaxPoolSize = 20;
});

// or bind from configuration section "SmtpPool"
services.AddSmtpPool(configuration);
```

```json
{
  "SmtpPool": {
    "Host": "smtp.example.com",
    "Port": 587,
    "UserName": "user",
    "Password": "secret",
    "MaxPoolSize": 20,
    "ConnectionLifetime": "00:10:00",
    "MaxIdleTime": "00:02:00",
    "EvictionInterval": "00:00:30",
    "AcquireTimeout": "00:00:02",
    "PingTimeout": "00:00:03",
    "SmtpTimeout": "00:00:05"
  }
}
```

Inject `SmtpConnectionPool` as a **singleton**. Dispose the host / root provider on shutdown so idle sockets are closed cleanly.

### Custom authentication (OAuth2, etc.)

```csharp
public sealed class OAuthSmtpConnector : ISmtpClientConnector
{
    public async Task<SmtpClient> ConnectAsync(CancellationToken ct = default)
    {
        var client = new SmtpClient();
        await client.ConnectAsync("smtp.gmail.com", 587, SecureSocketOptions.StartTls, ct);
        await client.AuthenticateAsync(new SaslMechanismOAuth2(user, accessToken), ct);
        return client;
    }
}

services.AddSmtpPool<OAuthSmtpConnector>(o =>
{
    o.Host = "smtp.gmail.com";
    o.Port = 587;
});
```

## Options

| Option | Default | Meaning |
|--------|---------|---------|
| `MaxPoolSize` | 20 | Max concurrent in-use connections |
| `ConnectionLifetime` | 10 min | Absolute TTL from creation |
| `MaxIdleTime` | 2 min | Idle eviction threshold |
| `EvictionInterval` | 30 s | Background cleanup period |
| `AcquireTimeout` | 2 s | Wait for a free slot |
| `PingTimeout` | 3 s | `NOOP` health-check timeout |
| `SmtpTimeout` | 5 s | Assigned to `SmtpClient.Timeout` |

## Metrics

Meter name: `MailKit.SmtpPool`

| Instrument | Type |
|------------|------|
| `smtp.pool.acquire.duration` | histogram (ms) |
| `smtp.pool.acquire.timeouts` | counter |
| `smtp.pool.connections.created` | counter |
| `smtp.pool.connections.reused` | counter |
| `smtp.pool.connections.discarded` | counter (`reason` tag) |
| `smtp.pool.evictions` | counter |
| `smtp.pool.ping.failures` | counter |
| `smtp.pool.connections.idle` | observable gauge |
| `smtp.pool.connections.in_use` | observable gauge |

OpenTelemetry:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter(SmtpPoolMetrics.MeterName));
```

## Behavior notes

- Idle connections are validated with SMTP `NOOP` before reuse.
- Expired, disconnected, or failed-ping connections are discarded.
- Cancelling `AcquireAsync` does **not** discard a still-healthy idle connection; it is returned to the pool.
- Background eviction removes TTL-/idle-expired connections without corrupting the pool semaphore, and cannot race with acquire to grow the idle set past `MaxPoolSize`.
- `SmtpClient` must not be used from multiple threads; one lease = one caller.
- Dispose the pool (`IAsyncDisposable` / `IDisposable`) on shutdown so idle sockets are closed. Outstanding leases are discarded when released.

## License

MIT
