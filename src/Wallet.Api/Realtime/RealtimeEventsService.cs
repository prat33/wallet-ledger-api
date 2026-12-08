using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Wallet.Application.Messaging;
using Wallet.Application.Realtime;
using Wallet.Infrastructure.Messaging;

namespace Wallet.Api.Realtime;

/// <summary>
/// Bridges RabbitMQ to SignalR. Every API instance consumes from its own private, auto-deleted
/// queue, so each instance sees every event and forwards it to the dashboards connected to it.
/// That is what lets the API scale out without a SignalR backplane. A missed push is harmless:
/// the dashboard reloads balances when it reconnects, and the ledger stays the source of truth.
/// </summary>
public sealed class RealtimeEventsService(
    RabbitMqConnection connection,
    RabbitMqSubscriber subscriber,
    IHubContext<WalletHub, IWalletClient> hub,
    ILogger<RealtimeEventsService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!connection.IsConfigured)
        {
            logger.LogInformation("RabbitMQ is not configured; real-time updates are off");
            return Task.CompletedTask;
        }

        return subscriber.RunAsync(queue: null, bindingKey: TransactionPosted.EventType, HandleAsync, stoppingToken);
    }

    private async Task HandleAsync(Guid messageId, string routingKey, ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken)
    {
        var posted = JsonSerializer.Deserialize<TransactionPosted>(body.Span, EventJson.Options)
                     ?? throw new InvalidOperationException($"Message {messageId} has an empty body.");

        foreach (var update in AccountUpdate.From(posted))
            await hub.Clients.Group(WalletHub.GroupFor(update.AccountId)).AccountUpdated(update);
    }
}
