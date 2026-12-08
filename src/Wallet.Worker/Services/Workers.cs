using System.Text.Json;
using Microsoft.Extensions.Options;
using Wallet.Application.Messaging;
using Wallet.Application.Notifications;
using Wallet.Application.Payouts;
using Wallet.Infrastructure.Messaging;

namespace Wallet.Worker.Services;

/// <summary>
/// Base for polling loops: run one unit of work in a fresh DI scope (fresh DbContext), keep going
/// while there is work, sleep when idle, and survive errors (database restarting, broker down)
/// instead of crashing the process.
/// </summary>
public abstract class PollingWorker(IServiceScopeFactory scopes, ILogger logger) : BackgroundService
{
    protected abstract TimeSpan IdleDelay { get; }

    /// <returns>True if there may be more work right away.</returns>
    protected abstract Task<bool> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await RunOnceAsync(scope.ServiceProvider, stoppingToken))
                    continue;

                await Task.Delay(IdleDelay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{Worker} failed; retrying in 5 seconds", GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}

/// <summary>Moves committed outbox rows to RabbitMQ.</summary>
public sealed class OutboxWorker(IServiceScopeFactory scopes, ILogger<OutboxWorker> logger)
    : PollingWorker(scopes, logger)
{
    protected override TimeSpan IdleDelay => TimeSpan.FromMilliseconds(250);

    protected override async Task<bool> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        await services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(cancellationToken) > 0;
}

/// <summary>Drives pending payouts to a final state, including ones interrupted by a crash.</summary>
public sealed class PayoutsWorker(
    IServiceScopeFactory scopes, IOptions<PayoutOptions> options, ILogger<PayoutsWorker> logger)
    : PollingWorker(scopes, logger)
{
    protected override TimeSpan IdleDelay => options.Value.PollInterval;

    protected override Task<bool> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<PayoutProcessor>().ProcessNextAsync(cancellationToken);
}

/// <summary>Consumes transaction events and builds the notifications read model.</summary>
public sealed class NotificationsWorker(
    RabbitMqSubscriber subscriber, IServiceScopeFactory scopes) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        subscriber.RunAsync(RabbitMqTopology.NotificationsQueue, TransactionPosted.EventType,
            async (messageId, _, body, cancellationToken) =>
            {
                var posted = JsonSerializer.Deserialize<TransactionPosted>(body.Span, EventJson.Options)
                             ?? throw new JsonException("Empty TransactionPosted message.");

                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NotificationProjector>()
                    .ProjectAsync(messageId, posted, cancellationToken);
            },
            stoppingToken);
}
