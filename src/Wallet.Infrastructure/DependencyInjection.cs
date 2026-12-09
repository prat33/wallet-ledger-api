using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Auth;
using Wallet.Application.Payouts;
using Wallet.Infrastructure.Auth;
using Wallet.Infrastructure.Caching;
using Wallet.Infrastructure.Health;
using Wallet.Infrastructure.Messaging;
using Wallet.Infrastructure.Payouts;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Wallet";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        // The connection string is read when the DbContext is first resolved, not at startup,
        // so tests can override configuration before anything touches the database.
        services.AddDbContext<WalletDbContext>((sp, options) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                                   ?? throw new InvalidOperationException(
                                       $"Connection string '{ConnectionStringName}' is not configured.");
            Configure(options, connectionString);
        });
        services.AddScoped<IWalletDbContext>(sp => sp.GetRequiredService<WalletDbContext>());

        // Payouts: the lease queue and the HTTP client for the outside bank.
        services.AddScoped<IPayoutQueue, PayoutQueue>();
        services.AddOptions<PayoutProviderOptions>().BindConfiguration(PayoutProviderOptions.SectionName);
        services.AddHttpClient<IPayoutProvider, HttpPayoutProvider>((sp, client) =>
        {
            var settings = sp.GetRequiredService<IOptions<PayoutProviderOptions>>().Value;
            client.BaseAddress = new Uri(settings.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = settings.Timeout;
        });

        // Redis: idempotency cache and distributed rate limiting. Both switch off when Redis isn't configured.
        services.AddSingleton<RedisConnection>();
        services.Replace(ServiceDescriptor.Singleton<IIdempotencyCache, RedisIdempotencyCache>());
        services.AddOptions<RateLimitingOptions>().BindConfiguration(RateLimitingOptions.SectionName);
        services.AddSingleton<IRateLimiter, RedisRateLimiter>();

        // RabbitMQ: outbox publishing and subscriptions.
        services.AddOptions<RabbitMqOptions>().BindConfiguration(RabbitMqOptions.SectionName);
        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<RabbitMqSubscriber>();
        services.AddScoped<OutboxDispatcher>();

        services.AddSingleton<IPasswordHashing, PasswordHashing>();

        // Readiness: PostgreSQL is required; Redis and RabbitMQ only degrade the service (see the checks).
        services.AddHealthChecks()
            .AddDbContextCheck<WalletDbContext>("postgres", HealthStatus.Unhealthy, [HealthTags.Ready])
            .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, [HealthTags.Ready])
            .AddCheck<RabbitMqHealthCheck>("rabbitmq", HealthStatus.Degraded, [HealthTags.Ready]);

        return services;
    }

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
}

/// <summary>Lets "dotnet ef migrations add" build the model without starting the API or reaching a database.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<WalletDbContext>
{
    public WalletDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<WalletDbContext>();
        DependencyInjection.Configure(options, "Host=localhost;Database=wallet;Username=wallet;Password=wallet");
        return new WalletDbContext(options.Options);
    }
}
