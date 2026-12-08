using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Common;
using Wallet.Application.Ledger;
using Wallet.Domain;

namespace Wallet.Application.Payouts;

/// <summary>
/// Drives payouts to a final state. The same code path handles a brand-new payout and one that
/// was interrupted by a crash, because "interrupted" just means "still Pending after its lease ran
/// out". There is no separate recovery mode to get wrong.
/// </summary>
public sealed class PayoutProcessor(
    IWalletDbContext db,
    IPayoutQueue queue,
    IPayoutProvider bank,
    LedgerWriter writer,
    TimeProvider clock,
    IOptions<PayoutOptions> options,
    ILogger<PayoutProcessor> logger)
{
    /// <summary>Processes at most one payout. Returns false when nothing was due.</summary>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();

        // Short transaction 1: claim the payout under a lease, and commit straight away.
        var payoutId = await queue.ClaimNextAsync(now, now + settings.LeaseDuration, cancellationToken);
        if (payoutId is null)
            return false;

        db.ResetTracking();
        var payout = await db.Payouts.SingleAsync(p => p.Id == payoutId, cancellationToken);
        logger.LogInformation("Processing payout {PayoutId}, attempt {Attempt}", payout.Id, payout.Attempts);

        await HangIf(PayoutFault.HangBeforeBankCall, cancellationToken);

        // The bank call happens OUTSIDE any database transaction: never hold locks or a connection
        // while waiting on a network call that may take seconds.
        PayoutOutcome outcome;
        try
        {
            outcome = await bank.SendAsync(
                new PayoutInstruction(payout.Id, payout.Amount, payout.Currency, payout.Destination), cancellationToken);
        }
        catch (PayoutProviderUnavailableException ex)
        {
            var delay = Backoff(payout.Attempts, settings);
            logger.LogWarning("Bank unavailable for payout {PayoutId}; retrying in {Delay}: {Error}",
                payout.Id, delay, ex.Message);
            payout.ScheduleRetry(ex.Message, delay, clock.GetUtcNow());
            await SaveResultAsync(payout, cancellationToken);
            return true;
        }

        await HangIf(PayoutFault.HangAfterBankCall, cancellationToken);

        // Short transaction 2: record the bank's answer and move the money accordingly.
        switch (outcome)
        {
            case PayoutOutcome.Accepted accepted:
                writer.Post(payout.Complete(accepted.BankReference, clock.GetUtcNow()));
                break;

            case PayoutOutcome.Rejected rejected:
                var account = await db.Accounts.SingleAsync(a => a.Id == payout.AccountId, cancellationToken);
                writer.Post(payout.Reverse(account, rejected.Reason, clock.GetUtcNow()), account);
                break;
        }

        await SaveResultAsync(payout, cancellationToken);
        return true;
    }

    private async Task SaveResultAsync(Payout payout, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Payout {PayoutId} is now {Status}", payout.Id, payout.Status);
        }
        catch (ConcurrencyConflictException)
        {
            // Someone else changed the payout (our lease expired and another worker finished it) or the
            // account (a concurrent transfer). Nothing was written. The payout stays Pending and is
            // picked up again when the lease expires; the bank call is idempotent, so that is safe.
            logger.LogWarning("Payout {PayoutId} changed concurrently; leaving it for the next attempt", payout.Id);
        }
    }

    internal static TimeSpan Backoff(int attempts, PayoutOptions settings)
    {
        var exponential = settings.RetryBaseDelay * Math.Pow(2, Math.Max(0, attempts - 1));
        var capped = exponential < settings.RetryMaxDelay ? exponential : settings.RetryMaxDelay;
        // Up to 20% jitter, so payouts that failed together don't all retry at the same instant.
        return capped * (1 + Random.Shared.NextDouble() * 0.2);
    }

    private async Task HangIf(PayoutFault point, CancellationToken cancellationToken)
    {
        if (options.Value.FaultInjection != point)
            return;

        logger.LogWarning("Fault injection: hanging at {Point}", point);
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
