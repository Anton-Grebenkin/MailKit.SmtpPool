using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MailKit.SmtpPool.DependencyInjection;

/// <summary>
/// DI registration helpers for <see cref="SmtpConnectionPool"/>.
/// </summary>
public static class SmtpPoolServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="SmtpConnectionPool"/> as a singleton with the default connector.
    /// </summary>
    public static IServiceCollection AddSmtpPool(
        this IServiceCollection services,
        Action<SmtpPoolOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<SmtpPoolOptions>().Configure(configure);
        return RegisterCore(services);
    }

    /// <summary>
    /// Registers <see cref="SmtpConnectionPool"/> as a singleton, binding options from configuration.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="sectionName">
    /// Configuration section name. Defaults to <see cref="SmtpPoolOptions.SectionName"/> (<c>SmtpPool</c>).
    /// </param>
    public static IServiceCollection AddSmtpPool(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = SmtpPoolOptions.SectionName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(sectionName);

        services.Configure<SmtpPoolOptions>(configuration.GetSection(sectionName));
        return RegisterCore(services);
    }

    /// <summary>
    /// Registers <see cref="SmtpConnectionPool"/> with a custom <see cref="ISmtpClientConnector"/>.
    /// </summary>
    public static IServiceCollection AddSmtpPool<TConnector>(
        this IServiceCollection services,
        Action<SmtpPoolOptions> configure)
        where TConnector : class, ISmtpClientConnector
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<SmtpPoolOptions>().Configure(configure);
        services.RemoveAll<ISmtpClientConnector>();
        services.AddSingleton<ISmtpClientConnector, TConnector>();
        return RegisterCore(services);
    }

    private static IServiceCollection RegisterCore(IServiceCollection services)
    {
        services.TryAddSingleton<ISmtpClientConnector, DefaultSmtpClientConnector>();
        services.TryAddSingleton<ISmtpConnectionHealthCheck, SmtpNoOpHealthCheck>();

        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SmtpPoolOptions>>().Value;
            options.Validate();
            var connector = sp.GetRequiredService<ISmtpClientConnector>();
            var healthCheck = sp.GetRequiredService<ISmtpConnectionHealthCheck>();
            var logger = sp.GetService<ILogger<SmtpConnectionPool>>();
            return new SmtpConnectionPool(options, connector, healthCheck, logger);
        });

        return services;
    }
}
