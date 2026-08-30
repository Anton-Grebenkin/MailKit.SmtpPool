using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MailKit.SmtpPool;

/// <summary>
/// OpenTelemetry-compatible metrics for <see cref="SmtpConnectionPool"/>.
/// Meter name: <see cref="MeterName"/> (<c>MailKit.SmtpPool</c>).
/// </summary>
public static class SmtpPoolMetrics
{
    /// <summary>
    /// Meter name used by this library. Register with OpenTelemetry via <c>AddMeter(SmtpPoolMetrics.MeterName)</c>.
    /// </summary>
    public const string MeterName = "MailKit.SmtpPool";

    private static readonly Meter Meter = new(MeterName, "1.0.0");
    private static readonly ConcurrentDictionary<Guid, GaugeRegistration> Gauges = new();
    private static int _gaugesCreated;

    /// <summary>Time spent waiting to acquire a pool slot, in milliseconds.</summary>
    public static readonly Histogram<double> AcquireDuration =
        Meter.CreateHistogram<double>(
            "smtp.pool.acquire.duration",
            unit: "ms",
            description: "Time spent waiting to acquire a connection from the pool");

    /// <summary>Number of acquire attempts that timed out because the pool was exhausted.</summary>
    public static readonly Counter<long> AcquireTimeouts =
        Meter.CreateCounter<long>(
            "smtp.pool.acquire.timeouts",
            unit: "{timeout}",
            description: "Acquire attempts that timed out because the pool was exhausted");

    /// <summary>New TCP/SMTP connections created.</summary>
    public static readonly Counter<long> ConnectionsCreated =
        Meter.CreateCounter<long>(
            "smtp.pool.connections.created",
            unit: "{connection}",
            description: "New SMTP connections created");

    /// <summary>Idle connections successfully reused.</summary>
    public static readonly Counter<long> ConnectionsReused =
        Meter.CreateCounter<long>(
            "smtp.pool.connections.reused",
            unit: "{connection}",
            description: "Idle connections reused from the pool");

    /// <summary>Connections discarded (tag <c>reason</c>).</summary>
    public static readonly Counter<long> ConnectionsDiscarded =
        Meter.CreateCounter<long>(
            "smtp.pool.connections.discarded",
            unit: "{connection}",
            description: "Connections discarded from the pool");

    /// <summary>Connections removed by a single eviction pass.</summary>
    public static readonly Counter<long> Evictions =
        Meter.CreateCounter<long>(
            "smtp.pool.evictions",
            unit: "{connection}",
            description: "Connections removed by an eviction pass");

    /// <summary>NOOP health checks that failed.</summary>
    public static readonly Counter<long> PingFailures =
        Meter.CreateCounter<long>(
            "smtp.pool.ping.failures",
            unit: "{failure}",
            description: "NOOP health checks that failed");

    internal static IDisposable RegisterGauges(Func<int> getIdleCount, Func<int> getInUseCount)
    {
        EnsureObservableGauges();

        var id = Guid.NewGuid();
        Gauges[id] = new GaugeRegistration(getIdleCount, getInUseCount);
        return new GaugeSubscription(id);
    }

    internal static void RecordDiscard(string reason) =>
        ConnectionsDiscarded.Add(1, new TagList { { "reason", reason } });

    private static void EnsureObservableGauges()
    {
        if (Interlocked.Exchange(ref _gaugesCreated, 1) == 1)
            return;

        Meter.CreateObservableGauge(
            "smtp.pool.connections.idle",
            () => Gauges.Values.Sum(g => Safe(g.GetIdleCount)),
            unit: "{connection}",
            description: "Connections waiting in the idle queue");

        Meter.CreateObservableGauge(
            "smtp.pool.connections.in_use",
            () => Gauges.Values.Sum(g => Safe(g.GetInUseCount)),
            unit: "{connection}",
            description: "Connections currently leased to callers");
    }

    private static int Safe(Func<int> getter)
    {
        try
        {
            return getter();
        }
        catch
        {
            return 0;
        }
    }

    private sealed record GaugeRegistration(Func<int> GetIdleCount, Func<int> GetInUseCount);

    private sealed class GaugeSubscription(Guid id) : IDisposable
    {
        public void Dispose() => Gauges.TryRemove(id, out _);
    }
}
