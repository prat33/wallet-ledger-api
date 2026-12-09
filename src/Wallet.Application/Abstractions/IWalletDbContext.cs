using Microsoft.EntityFrameworkCore;
using Wallet.Application.Idempotency;
using Wallet.Application.Messaging;
using Wallet.Application.Notifications;
using Wallet.Domain;

namespace Wallet.Application.Abstractions;

/// <summary>
/// The persistence port the use cases depend on. It exposes EF Core DbSets directly instead of
/// hiding them behind generic repositories: a DbContext already is a unit of work plus
/// repositories, and wrapping it again adds code without adding a seam we need.
/// Infrastructure implements it and translates database errors into the exceptions in
/// <c>Wallet.Application.Common</c>, so this layer never sees Npgsql types.
/// </summary>
public interface IWalletDbContext
{
    DbSet<User> Users { get; }
    DbSet<Account> Accounts { get; }
    DbSet<LedgerTransaction> Transactions { get; }
    DbSet<LedgerEntry> Entries { get; }
    DbSet<IdempotencyRecord> IdempotencyRecords { get; }
    DbSet<OutboxMessage> OutboxMessages { get; }
    DbSet<Payout> Payouts { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<ProcessedMessage> ProcessedMessages { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Forgets every tracked entity, so a retry starts from freshly read rows.</summary>
    void ResetTracking();
}
