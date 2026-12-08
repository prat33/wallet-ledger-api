using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Application.Common;
using Wallet.Application.Messaging;
using Wallet.Domain;

namespace Wallet.Application.Notifications;

/// <summary>A message shown to the account holder ("Received 125.00 INR"). A read model built from events.</summary>
public sealed class Notification
{
    private Notification()
    {
        Text = null!;
    }

    public Notification(Guid accountId, Guid transactionId, TransactionType kind, long amount, string text,
        DateTimeOffset createdAt)
    {
        AccountId = accountId;
        TransactionId = transactionId;
        Kind = kind;
        Amount = amount;
        Text = text;
        CreatedAt = createdAt;
    }

    public long Id { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid TransactionId { get; private set; }
    public TransactionType Kind { get; private set; }
    public long Amount { get; private set; }
    public string Text { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>
/// Inbox record: "consumer X has handled message Y". RabbitMQ delivers at least once, so the same
/// message can arrive twice. Recording its id in the same transaction as the side effects makes
/// handling it a second time a no-op.
/// </summary>
public sealed class ProcessedMessage
{
    private ProcessedMessage()
    {
        Consumer = null!;
    }

    public ProcessedMessage(string consumer, Guid messageId, DateTimeOffset processedAt)
    {
        Consumer = consumer;
        MessageId = messageId;
        ProcessedAt = processedAt;
    }

    public string Consumer { get; private set; }
    public Guid MessageId { get; private set; }
    public DateTimeOffset ProcessedAt { get; private set; }
}

public sealed record NotificationDto(long Id, TransactionType Kind, long Amount, string Text, DateTimeOffset CreatedAt);

/// <summary>Turns <see cref="TransactionPosted"/> events into notifications, exactly once per message.</summary>
public sealed class NotificationProjector(IWalletDbContext db, TimeProvider clock)
{
    public const string ConsumerName = "notifications";

    /// <returns>False if the message had already been handled.</returns>
    public async Task<bool> ProjectAsync(Guid messageId, TransactionPosted posted, CancellationToken cancellationToken)
    {
        db.ResetTracking();

        if (await db.ProcessedMessages.AnyAsync(
                m => m.Consumer == ConsumerName && m.MessageId == messageId, cancellationToken))
            return false;

        // Only customer accounts get notifications; system accounts have no BalanceAfter.
        foreach (var entry in posted.Entries.Where(e => e.BalanceAfter is not null))
        {
            db.Notifications.Add(new Notification(entry.AccountId, posted.TransactionId, posted.Type, entry.Amount,
                Describe(posted.Type, entry.Amount, posted.Currency), posted.OccurredAt));
        }

        db.ProcessedMessages.Add(new ProcessedMessage(ConsumerName, messageId, clock.GetUtcNow()));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DuplicateMessageException)
        {
            // The same message was being handled concurrently and the other copy won.
            return false;
        }
    }

    public static string Describe(TransactionType type, long amount, string currency)
    {
        // All supported currencies have two decimal places.
        var money = $"{(Math.Abs(amount) / 100m).ToString("N2", CultureInfo.InvariantCulture)} {currency}";
        return type switch
        {
            TransactionType.Deposit => $"Deposited {money}",
            TransactionType.Withdrawal => $"Withdrew {money}",
            TransactionType.Transfer when amount > 0 => $"Received {money}",
            TransactionType.Transfer => $"Sent {money}",
            TransactionType.PayoutReserved => $"Payout of {money} requested",
            TransactionType.PayoutReversed => $"Payout of {money} was rejected and refunded",
            _ => $"{type}: {money}",
        };
    }
}
