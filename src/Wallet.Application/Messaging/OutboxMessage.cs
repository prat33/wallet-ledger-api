using System.Text.Json;

namespace Wallet.Application.Messaging;

/// <summary>
/// An event waiting to be published to the message broker (transactional outbox).
///
/// The problem it solves: "save to the database, then publish to RabbitMQ" is two systems, so a
/// crash between the two either loses the event or publishes an event for a write that never
/// committed. Instead, the event is saved as a row in the SAME transaction as the ledger write,
/// and a separate dispatcher publishes saved rows. An event exists if and only if its write
/// committed. A crash after publishing but before marking the row as published only causes a
/// duplicate, which consumers are built to ignore.
/// </summary>
public sealed class OutboxMessage
{
    private OutboxMessage()
    {
        Type = null!;
        Payload = null!;
    }

    private OutboxMessage(string type, string payload, DateTimeOffset occurredAt)
    {
        Id = Guid.CreateVersion7(occurredAt);
        Type = type;
        Payload = payload;
        OccurredAt = occurredAt;
    }

    /// <summary>Also used as the broker message id, which consumers use to drop duplicates.</summary>
    public Guid Id { get; private set; }

    /// <summary>Event type; doubles as the RabbitMQ routing key, e.g. "transaction.posted".</summary>
    public string Type { get; private set; }

    public string Payload { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }

    public static OutboxMessage Create<T>(string type, T payload, DateTimeOffset occurredAt) =>
        new(type, JsonSerializer.Serialize(payload, EventJson.Options), occurredAt);

    public void MarkPublished(DateTimeOffset now) => PublishedAt = now;
}
