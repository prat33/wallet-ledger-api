using Wallet.Application.Messaging;
using Wallet.Application.Notifications;
using Wallet.Domain;

namespace Wallet.Application.Realtime;

/// <summary>Pushed to dashboards watching an account whenever a transaction changes its balance.</summary>
/// <param name="Amount">Signed change for this account, in minor units.</param>
/// <param name="Balance">The account's balance right after the transaction.</param>
public sealed record AccountUpdate(
    Guid AccountId,
    Guid TransactionId,
    TransactionType Type,
    long Amount,
    long Balance,
    string Currency,
    string Text,
    DateTimeOffset OccurredAt)
{
    /// <summary>One update per customer account the transaction touched. System accounts are skipped.</summary>
    public static IEnumerable<AccountUpdate> From(TransactionPosted posted) =>
        posted.Entries
            .Where(e => e.BalanceAfter is not null)
            .Select(e => new AccountUpdate(
                e.AccountId,
                posted.TransactionId,
                posted.Type,
                e.Amount,
                e.BalanceAfter!.Value,
                posted.Currency,
                NotificationProjector.Describe(posted.Type, e.Amount, posted.Currency),
                posted.OccurredAt));
}
