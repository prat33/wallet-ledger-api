using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Abstractions;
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
