using MailKit.Net.Smtp;

namespace MailKit.SmtpPool;

/// <summary>
/// Validates whether a pooled <see cref="SmtpClient"/> is still usable.
/// </summary>
public interface ISmtpConnectionHealthCheck
{
    /// <summary>
    /// Fast local check (typically <see cref="SmtpClient.IsConnected"/>).
    /// </summary>
    bool IsConnected(SmtpClient client);

    /// <summary>
    /// Active health check (typically SMTP <c>NOOP</c>).
    /// Return <see langword="false"/> if the connection is dead.
    /// Propagate <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> is cancelled
    /// so the pool can return a still-healthy connection to idle instead of discarding it.
    /// </summary>
    Task<bool> PingAsync(SmtpClient client, TimeSpan timeout, CancellationToken cancellationToken = default);
}
