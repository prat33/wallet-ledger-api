using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wallet.Application.Abstractions;
using Wallet.Application.Accounts;
using Wallet.Application.Idempotency;
using Wallet.Application.Ledger;
using Wallet.Application.Notifications;
using Wallet.Application.Payouts;

namespace Wallet.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<LedgerOptions>().BindConfiguration(LedgerOptions.SectionName);
        services.AddOptions<PayoutOptions>().BindConfiguration(PayoutOptions.SectionName);

        // Infrastructure replaces this with the Redis cache when Redis is configured.
        services.TryAddSingleton<IIdempotencyCache, NoIdempotencyCache>();

        services.AddScoped<IdempotentExecutor>();
        services.AddScoped<LedgerWriter>();
        services.AddScoped<AccountService>();
        services.AddScoped<LedgerService>();
        services.AddScoped<PayoutService>();
        services.AddScoped<PayoutProcessor>();
        services.AddScoped<NotificationProjector>();
        return services;
    }
}
