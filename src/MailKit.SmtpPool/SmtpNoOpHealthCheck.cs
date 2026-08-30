using MailKit.Net.Smtp;

namespace MailKit.SmtpPool;

/// <summary>
/// Default health check using <see cref="SmtpClient.IsConnected"/> and SMTP <c>NOOP</c>.
/// </summary>
public sealed class SmtpNoOpHealthCheck : ISmtpConnectionHealthCheck
{
    /// <inheritdoc />
    public bool IsConnected(SmtpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.IsConnected;
    }

    /// <inheritdoc />
    public async Task<bool> PingAsync(SmtpClient client, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            await client.NoOpAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
