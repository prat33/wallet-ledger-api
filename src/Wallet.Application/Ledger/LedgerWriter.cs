using Wallet.Application.Abstractions;
using Wallet.Application.Messaging;
using Wallet.Domain;

namespace Wallet.Application.Ledger;

/// <summary>
/// The one place a ledger transaction is added to the unit of work. It always adds the matching
/// outbox event too, so no code path can post money without telling the rest of the system.
/// </summary>
public sealed class LedgerWriter(IWalletDbContext db)
{
    public void Post(LedgerTransaction transaction, params Account[] touched)
    {
        db.Transactions.Add(transaction);
        db.OutboxMessages.Add(OutboxMessage.Create(
            TransactionPosted.EventType, TransactionPosted.From(transaction, touched), transaction.CreatedAt));
    }
}
