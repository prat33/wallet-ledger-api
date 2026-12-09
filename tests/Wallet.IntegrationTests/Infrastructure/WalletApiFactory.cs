using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;
using Wallet.Application.Payouts;
using Wallet.FakeBank;
using Wallet.Infrastructure.Persistence;
using Wallet.Worker;

namespace Wallet.IntegrationTests.Infrastructure;

/// <summary>
/// The whole system for integration tests:
/// <list type="bullet">
/// <item>PostgreSQL, RabbitMQ and Redis in Docker via Testcontainers,</item>
/// <item>the real API hosted in memory,</item>
/// <item>the fake bank on a real local port (so a separate worker process can reach it),</item>
/// <item>a background worker publishing the outbox and building notifications.</item>
/// </list>
/// Without Docker, see <see cref="TestEnvironment"/> for using existing services instead.
/// </summary>
public sealed class WalletApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer? _postgres =
        TestEnvironment.DockerMode ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;

    private readonly RabbitMqContainer? _rabbit =
        TestEnvironment.DockerMode ? new RabbitMqBuilder("rabbitmq:4-alpine").Build() : null;

    private readonly RedisContainer? _redis =
        TestEnvironment.DockerMode ? new RedisBuilder("redis:7-alpine").Build() : null;

    private WebApplication? _bank;
    private IHost? _eventsWorker;

    // PostgreSQL allows 100 connections by default and Npgsql's pool also defaults to 100, so under
    // heavy parallel load the app could ask for more than the server allows. Capping the pool makes
    // extra requests wait for a free connection instead of failing.
    public string ConnectionString =>
        (_postgres?.GetConnectionString() ?? TestEnvironment.ExternalDatabase!) + ";Maximum Pool Size=40";

    public string? RabbitConnectionString => _rabbit?.GetConnectionString() ?? TestEnvironment.ExternalRabbitMq;
    public string? RedisConnectionString => _redis?.GetConnectionString() ?? TestEnvironment.ExternalRedis;

    public string BankUrl { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Task.WhenAll(new[]
            {
                _postgres?.StartAsync(), _rabbit?.StartAsync(), _redis?.StartAsync(),
            }
            .OfType<Task>());

        _bank = FakeBankApp.Build([], new Dictionary<string, string?> { ["urls"] = "http://127.0.0.1:0" });
        await _bank.StartAsync();
        BankUrl = _bank.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
            .Addresses.First();

        // Building the API host applies the migrations; the workers need the tables to exist.
        _ = Server;

        if (RabbitConnectionString is not null)
        {
            _eventsWorker = WorkerHost.Create([], WorkerSettings(outbox: true, notifications: true, payouts: false));
            await _eventsWorker.StartAsync();
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Wallet", ConnectionString);
        builder.UseSetting("ConnectionStrings:Redis", RedisConnectionString);
        builder.UseSetting("RabbitMq:ConnectionString", RabbitConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jwt:SigningKey", "integration-tests-signing-key-0123456789abcdef");
        // High enough that parallel tests rarely surface a 409; the tests still retry if one does.
        builder.UseSetting("Ledger:MaxConcurrencyAttempts", "10");
        // Effectively unlimited, except in the test that is about rate limiting.
        builder.UseSetting("RateLimiting:PermitLimit", "1000000");
        builder.UseSetting("RateLimiting:KeyPrefix", $"rl-{Guid.NewGuid():N}");
    }

    /// <summary>Configuration for a worker (in-process or child process) pointed at the test services.</summary>
    public Dictionary<string, string?> WorkerSettings(
        bool outbox = false, bool notifications = false, bool payouts = true, PayoutFault fault = PayoutFault.None) =>
        new()
        {
            ["ConnectionStrings:Wallet"] = ConnectionString,
            ["RabbitMq:ConnectionString"] = RabbitConnectionString,
            ["PayoutProvider:BaseUrl"] = BankUrl,
            ["Worker:Outbox"] = outbox.ToString(),
            ["Worker:Notifications"] = notifications.ToString(),
            ["Worker:Payouts"] = payouts.ToString(),
            // Short timings so recovery tests finish in seconds rather than minutes.
            ["Payouts:LeaseDuration"] = "00:00:02",
            ["Payouts:RetryBaseDelay"] = "00:00:00.200",
            ["Payouts:PollInterval"] = "00:00:00.100",
            ["Payouts:FaultInjection"] = fault.ToString(),
            ["Logging:LogLevel:Default"] = "Warning",
        };

    /// <summary>Starts a payout worker inside the test process.</summary>
    public async Task<IHost> StartPayoutWorkerAsync()
    {
        var host = WorkerHost.Create([], WorkerSettings());
        await host.StartAsync();
        return host;
    }

    /// <summary>
    /// Starts the real worker executable as a separate OS process, so a test can kill it the way a
    /// crash or an OOM kill would: no graceful shutdown, no finally blocks.
    /// </summary>
    public Process StartWorkerProcess(PayoutFault fault)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { WorkerExecutablePath() },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
        foreach (var (key, value) in WorkerSettings(fault: fault))
            start.Environment[key.Replace(":", "__")] = value;

        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the worker.");
        // Drain output so the child never blocks on a full pipe.
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>
    /// The worker's own build output (src/Wallet.Worker/bin/...), not the copy in this test project's
    /// folder: that copy resolves dependencies against the test project's ASP.NET framework and can't run alone.
    /// </summary>
    private static string WorkerExecutablePath()
    {
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = testOutput.Name;              // net10.0
        var configuration = testOutput.Parent!.Name; // Debug or Release
        var root = testOutput;
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "WalletLedger.slnx")))
            root = root.Parent;

        var path = Path.Combine(root?.FullName ?? throw new InvalidOperationException("Repository root not found."),
            "src", "Wallet.Worker", "bin", configuration, framework, "Wallet.Worker.dll");
        return File.Exists(path) ? path : throw new FileNotFoundException("Build the worker first.", path);
    }

    public async Task<IReadOnlyList<BankPayoutView>> GetBankPayoutsAsync()
    {
        using var http = new HttpClient { BaseAddress = new Uri(BankUrl) };
        return (await http.GetFromJsonAsync<List<BankPayoutView>>("/payouts", WalletClient.Json))!;
    }

    public async Task<T> QueryDbAsync<T>(Func<WalletDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<WalletDbContext>());
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        if (_eventsWorker is not null)
        {
            await _eventsWorker.StopAsync();
            _eventsWorker.Dispose();
        }

        if (_bank is not null)
            await _bank.DisposeAsync();

        await base.DisposeAsync();

        foreach (var container in new IAsyncDisposable?[] { _postgres, _rabbit, _redis }.OfType<IAsyncDisposable>())
            await container.DisposeAsync();
    }
}

public sealed record BankPayoutView(Guid PayoutId, long Amount, string Destination, string? Reference,
    string? Rejection, int RequestCount, int Attempts);

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<WalletApiFactory>
{
    public const string Name = "api";
}
