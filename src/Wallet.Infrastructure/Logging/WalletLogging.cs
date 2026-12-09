using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Formatting.Compact;

namespace Wallet.Infrastructure.Logging;

public static class WalletLogging
{
    /// <summary>
    /// Serilog for the API and the worker. Locally: readable console lines. Elsewhere: one JSON
    /// object per event on stdout, which Azure Container Apps (and most platforms) collect and
    /// index, so properties like AccountId or PayoutId stay queryable instead of buried in text.
    /// Levels come from the "Serilog" configuration section.
    /// </summary>
    public static IServiceCollection AddWalletLogging(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, string application) =>
        services.AddSerilog((provider, logger) =>
        {
            logger
                .ReadFrom.Configuration(configuration)
                .ReadFrom.Services(provider)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Application", application);

            if (environment.IsDevelopment())
                logger.WriteTo.Console(
                    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
            else
                logger.WriteTo.Console(new RenderedCompactJsonFormatter());
        });
}
