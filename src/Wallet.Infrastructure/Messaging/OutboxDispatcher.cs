using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Wallet.Application.Messaging;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.Messaging;

/// <summary>
/// Publishes outbox rows to RabbitMQ with publisher confirms. A row is marked published only
/// after the broker confirmed it, so a crash at any point leads to a re-publish (duplicate),
/// never to a lost event.
/// </summary>
public sealed class OutboxDispatcher(
    WalletDbContext db,
    RabbitMqConnection connection,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger)
{
    private const int BatchSize = 50;

    /// <returns>How many messages were published.</returns>
    public async Task<int> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // SKIP LOCKED lets several dispatchers run side by side without publishing the same rows
        // at the same moment; each takes a different batch.
        var batch = await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                 WHERE published_at IS NULL
                 ORDER BY occurred_at, id
                 LIMIT {BatchSize}
                 FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        if (batch.Count == 0)
            return 0;

        var conn = await connection.GetAsync(cancellationToken);
        // Confirmation tracking: each publish completes only when the broker has taken responsibility
        // for the message, and throws if it refused it.
        await using var channel = await conn.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await RabbitMqTopology.DeclareAsync(channel, cancellationToken);

        foreach (var message in batch)
        {
            var properties = new BasicProperties
            {
                MessageId = message.Id.ToString(),
                Type = message.Type,
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                Timestamp = new AmqpTimestamp(message.OccurredAt.ToUnixTimeSeconds()),
            };

            await channel.BasicPublishAsync(RabbitMqTopology.Exchange, message.Type, mandatory: false, properties,
                Encoding.UTF8.GetBytes(message.Payload), cancellationToken);
            message.MarkPublished(clock.GetUtcNow());
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogDebug("Published {Count} outbox messages", batch.Count);
        return batch.Count;
    }
}
