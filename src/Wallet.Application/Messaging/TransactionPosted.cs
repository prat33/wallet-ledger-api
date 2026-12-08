using System.Text.Json;
using System.Text.Json.Serialization;
using Wallet.Domain;

namespace Wallet.Application.Messaging;

/// <summary>JSON settings shared by everything that writes or reads events.</summary>
public static class EventJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>
/// Published after every ledger transaction commits. Consumers: the notifications projection
/// (worker) and the real-time push to dashboards (API).
/// </summary>
public sealed record TransactionPosted(
    Guid TransactionId,
    TransactionType Type,
    string Currency,
    long Amount,
    DateTimeOffset OccurredAt,
    IReadOnlyList<PostedEntry> Entries)
{
    public const string EventType = "transaction.posted";

    /// <param name="transaction">The transaction just posted.</param>
    /// <param name="touched">The customer accounts it changed, with their balances already updated.</param>
    public static TransactionPosted From(LedgerTransaction transaction, IReadOnlyCollection<Account> touched) =>
        new(transaction.Id, transaction.Type, transaction.Currency, transaction.Amount, transaction.CreatedAt,
            transaction.Entries.Select(e =>
            {
                var account = touched.FirstOrDefault(a => a.Id == e.AccountId);
                return new PostedEntry(e.AccountId, e.Amount, account?.Balance);
            }).ToList());
}

/// <param name="AccountId">The account the entry was posted to.</param>
/// <param name="Amount">Signed amount in minor units.</param>
/// <param name="BalanceAfter">New balance for customer accounts; null for system accounts, which keep no cached balance.</param>
public sealed record PostedEntry(Guid AccountId, long Amount, long? BalanceAfter);
