using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Accounts;
using Wallet.Application.Idempotency;
using Wallet.Application.Ledger;

namespace Wallet.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddOptions<LedgerOptions>().BindConfiguration(LedgerOptions.SectionName);

        services.AddScoped<IdempotentExecutor>();
        services.AddScoped<AccountService>();
        services.AddScoped<LedgerService>();
        return services;
    }
}
