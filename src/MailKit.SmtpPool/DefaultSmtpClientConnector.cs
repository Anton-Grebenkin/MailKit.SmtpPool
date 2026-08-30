using MailKit.Net.Smtp;
using Microsoft.Extensions.Options;

namespace MailKit.SmtpPool;

/// <summary>
/// Default connector that connects with <see cref="SmtpPoolOptions.SecureSocketOptions"/>
/// and authenticates when username and password are configured.
/// </summary>
public sealed class DefaultSmtpClientConnector : ISmtpClientConnector
{
    private readonly SmtpPoolOptions _options;

    /// <summary>
    /// Creates a connector from options.
    /// </summary>
    public DefaultSmtpClientConnector(SmtpPoolOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options.Clone();
    }

    /// <summary>
    /// Creates a connector from <see cref="IOptions{TOptions}"/>.
    /// </summary>
    public DefaultSmtpClientConnector(IOptions<SmtpPoolOptions> options)
        : this(options?.Value ?? throw new ArgumentNullException(nameof(options)))
    {
    }

    /// <inheritdoc />
    public async Task<SmtpClient> ConnectAsync(CancellationToken cancellationToken = default)
    {
        var client = new SmtpClient();

        try
        {
            await client.ConnectAsync(
                _options.Host,
                _options.Port,
                _options.SecureSocketOptions,
                cancellationToken).ConfigureAwait(false);

            if (_options.NeedsAuthentication)
            {
                await client.AuthenticateAsync(
                    _options.UserName!,
                    _options.Password!,
                    cancellationToken).ConfigureAwait(false);
            }

            client.Timeout = checked((int)_options.SmtpTimeout.TotalMilliseconds);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
