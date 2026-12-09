using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Application.Auth;
using Wallet.Application.Common;
using Wallet.Application.Idempotency;
using Wallet.Domain;

namespace Wallet.Application.Ledger;

public sealed record EntryDto(Guid AccountId, long Amount);

public sealed record TransactionDto(
    Guid Id, TransactionType Type, string Currency, long Amount, DateTimeOffset CreatedAt, IReadOnlyList<EntryDto> Entries)
{
    public static TransactionDto From(LedgerTransaction t) =>
        new(t.Id, t.Type, t.Currency, t.Amount, t.CreatedAt,
            t.Entries.Select(e => new EntryDto(e.AccountId, e.Amount)).ToList());
}

/// <summary>The money-moving use cases. Every one runs through <see cref="IdempotentExecutor"/>.</summary>
public sealed class LedgerService(
    IWalletDbContext db, IdempotentExecutor executor, LedgerWriter writer, ICurrentUser currentUser, TimeProvider clock)
{
    public Task<TransactionDto> DepositAsync(
        Guid accountId, long amount, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(
            idempotencyKey,
            IdempotentExecutor.Fingerprint("deposit", accountId, amount),
            async () =>
            {
                var account = await LoadOwnedAsync(accountId, cancellationToken);
                return Record(LedgerTransaction.Deposit(account, amount, clock.GetUtcNow()), account);
            },
            cancellationToken);

    public Task<TransactionDto> WithdrawAsync(
        Guid accountId, long amount, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(
            idempotencyKey,
            IdempotentExecutor.Fingerprint("withdraw", accountId, amount),
            async () =>
            {
                var account = await LoadOwnedAsync(accountId, cancellationToken);
                return Record(LedgerTransaction.Withdraw(account, amount, clock.GetUtcNow()), account);
            },
            cancellationToken);

    public Task<TransactionDto> TransferAsync(
        Guid fromAccountId, Guid toAccountId, long amount, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(
            idempotencyKey,
            IdempotentExecutor.Fingerprint("transfer", fromAccountId, toAccountId, amount),
            async () =>
            {
                var accounts = await db.Accounts
                    .Where(a => (a.Id == fromAccountId || a.Id == toAccountId) && a.Type == AccountType.Customer)
                    .ToListAsync(cancellationToken);

                // Money can be sent to anyone's account, but only from one of your own.
                var from = accounts.SingleOrDefault(a => a.Id == fromAccountId && a.IsOwnedBy(currentUser.RequireUserId()))
                           ?? throw new NotFoundException("Account", fromAccountId);
                var to = accounts.SingleOrDefault(a => a.Id == toAccountId)
                         ?? throw new NotFoundException("Account", toAccountId);

                return Record(LedgerTransaction.Transfer(from, to, amount, clock.GetUtcNow()), from, to);
            },
            cancellationToken);

    private TransactionDto Record(LedgerTransaction transaction, params Account[] touched)
    {
        writer.Post(transaction, touched);
        return TransactionDto.From(transaction);
    }

    // Tracked (no AsNoTracking): EF must see the balance change and send the version check with the update.
    // Someone else's account answers 404, like a missing one.
    private async Task<Account> LoadOwnedAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = currentUser.RequireUserId();
        return await db.Accounts.SingleOrDefaultAsync(
                   a => a.Id == id && a.Type == AccountType.Customer && a.OwnerId == userId, cancellationToken)
               ?? throw new NotFoundException("Account", id);
    }
}
