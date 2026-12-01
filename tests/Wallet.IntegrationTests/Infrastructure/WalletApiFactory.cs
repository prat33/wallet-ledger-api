using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Wallet.Infrastructure.Persistence;

namespace Wallet.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real API in memory against a real PostgreSQL started in Docker by Testcontainers.
/// Set WALLET_TEST_CONNECTION_STRING to run against an existing database instead (for machines
/// without Docker).
/// </summary>
public sealed class WalletApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string ExternalConnectionVariable = "WALLET_TEST_CONNECTION_STRING";

    private readonly PostgreSqlContainer? _postgres =
        Environment.GetEnvironmentVariable(ExternalConnectionVariable) is { Length: > 0 }
            ? null
            : new PostgreSqlBuilder("postgres:17-alpine").Build();

    // PostgreSQL allows 100 connections by default. Npgsql's pool also defaults to 100, so under
    // heavy parallel load the app could ask for more than the server allows. Capping the pool
    // makes extra requests wait for a free connection instead of failing.
    private string ConnectionString =>
        (_postgres?.GetConnectionString() ?? Environment.GetEnvironmentVariable(ExternalConnectionVariable)!)
        + ";Maximum Pool Size=50";

    public async Task InitializeAsync()
    {
        if (_postgres is not null)
            await _postgres.StartAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Wallet", ConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        // High enough that parallel tests rarely surface a 409; the tests still retry if one does.
        builder.UseSetting("Ledger:MaxConcurrencyAttempts", "10");
    }

    public async Task<T> QueryDbAsync<T>(Func<WalletDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<WalletDbContext>());
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        if (_postgres is not null)
            await _postgres.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<WalletApiFactory>
{
    public const string Name = "api";
}
