using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Application.Abstractions;
using Wallet.Application.Auth;
using Wallet.Application.Common;
using Wallet.Application.Idempotency;
using Wallet.Application.Messaging;
using Wallet.Application.Notifications;
using Wallet.Domain;

namespace Wallet.Infrastructure.Persistence;

public sealed class WalletDbContext(DbContextOptions<WalletDbContext> options) : DbContext(options), IWalletDbContext
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<LedgerTransaction> Transactions => Set<LedgerTransaction>();
    public DbSet<LedgerEntry> Entries => Set<LedgerEntry>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<Payout> Payouts => Set<Payout>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    public void ResetTracking() => ChangeTracker.Clear();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WalletDbContext).Assembly);

    /// <summary>
    /// Translates the database errors the use cases care about into Application exceptions,
    /// so the Application layer never depends on EF or Npgsql error types.
    /// </summary>
    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // An UPDATE ... WHERE xmin = @expected matched no row: the row changed since we read it.
            throw new ConcurrencyConflictException("The row was changed by another request.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.DeadlockDetected,
                                           })
        {
            // PostgreSQL aborted one of two transactions waiting on each other's rows. Nothing was
            // written, so it is safe to retry exactly like a version conflict.
            throw new ConcurrencyConflictException("A deadlock was detected; the request can be retried.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation,
                                               TableName: "idempotency_records",
                                           })
        {
            throw new DuplicateIdempotencyKeyException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation,
                                               TableName: "processed_messages",
                                           })
        {
            throw new DuplicateMessageException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation,
                                               TableName: "users",
                                           })
        {
            throw new EmailAlreadyRegisteredException(ex);
        }
    }
}
