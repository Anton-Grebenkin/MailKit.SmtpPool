using MailKit.Net.Smtp;

namespace MailKit.SmtpPool;

/// <summary>
/// Creates and prepares an <see cref="SmtpClient"/> for use in the pool
/// (connect, authenticate, apply timeouts, etc.).
/// </summary>
public interface ISmtpClientConnector
{
    /// <summary>
    /// Creates a connected (and optionally authenticated) <see cref="SmtpClient"/>.
    /// The caller owns disposal if this method throws after the client was created;
    /// successful returns transfer ownership to the pool.
    /// </summary>
    Task<SmtpClient> ConnectAsync(CancellationToken cancellationToken = default);
}
