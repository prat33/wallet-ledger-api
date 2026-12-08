using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Application.Common;
using Wallet.Application.Idempotency;
using Wallet.Application.Ledger;
using Wallet.Domain;

namespace Wallet.Application.Payouts;

public sealed record PayoutDto(
    Guid Id,
    Guid AccountId,
    string Currency,
    long Amount,
    string Destination,
    PayoutStatus Status,
    int Attempts,
    string? BankReference,
    string? FailureReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static PayoutDto From(Payout p) =>
        new(p.Id, p.AccountId, p.Currency, p.Amount, p.Destination, p.Status, p.Attempts, p.BankReference,
            p.FailureReason, p.CreatedAt, p.UpdatedAt);
}

public sealed class PayoutService(
    IWalletDbContext db, IdempotentExecutor executor, LedgerWriter writer, TimeProvider clock)
{
    /// <summary>
    /// Step 1 only: reserve the funds and record the payout, atomically. The bank is called later by
    /// the worker, so this request never waits on (or fails because of) the outside bank.
    /// </summary>
    public Task<PayoutDto> RequestAsync(
        Guid accountId, long amount, string destination, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(
            idempotencyKey,
            IdempotentExecutor.Fingerprint("payout", accountId, amount, destination),
            async () =>
            {
                var account = await db.Accounts
                                  .SingleOrDefaultAsync(a => a.Id == accountId && a.Type == AccountType.Customer,
                                      cancellationToken)
                              ?? throw new NotFoundException("Account", accountId);

                var (payout, reservation) = Payout.Request(account, amount, destination, clock.GetUtcNow());
                db.Payouts.Add(payout);
                writer.Post(reservation, account);
                return PayoutDto.From(payout);
            },
            cancellationToken);

    public async Task<PayoutDto> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var payout = await db.Payouts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellationToken)
                     ?? throw new NotFoundException("Payout", id);
        return PayoutDto.From(payout);
    }
}
