using Wallet.Application;
using Wallet.Infrastructure;
using Wallet.Infrastructure.Logging;
using Wallet.Worker.Services;

namespace Wallet.Worker;

/// <summary>Which background jobs this worker process runs. All on by default.</summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    public bool Outbox { get; set; } = true;
    public bool Notifications { get; set; } = true;
    public bool Payouts { get; set; } = true;
}

/// <summary>
/// Builds the worker host. Kept separate from Main so integration tests can start the same
/// worker in-process with their own configuration.
/// </summary>
public static class WorkerHost
{
    public static IHost Create(string[] args, IDictionary<string, string?>? overrides = null)
    {
        var builder = Host.CreateApplicationBuilder(args);
        if (overrides is not null)
            builder.Configuration.AddInMemoryCollection(overrides);

        builder.Services.AddWalletLogging(builder.Configuration, builder.Environment, "Wallet.Worker");
        builder.Services.AddApplication();
        builder.Services.AddInfrastructure();

        var jobs = builder.Configuration.GetSection(WorkerOptions.SectionName).Get<WorkerOptions>() ?? new WorkerOptions();
        if (jobs.Outbox)
            builder.Services.AddHostedService<OutboxWorker>();
        if (jobs.Notifications)
            builder.Services.AddHostedService<NotificationsWorker>();
        if (jobs.Payouts)
            builder.Services.AddHostedService<PayoutsWorker>();

        return builder.Build();
    }
}

internal static class EntryPoint
{
    private static Task Main(string[] args) => WorkerHost.Create(args).RunAsync();
}
