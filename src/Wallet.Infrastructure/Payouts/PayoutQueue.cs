using Microsoft.EntityFrameworkCore;
using Wallet.Application.Payouts;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.Payouts;

internal sealed class PayoutQueue(WalletDbContext db) : IPayoutQueue
{
    /// <summary>
    /// One atomic statement. FOR UPDATE SKIP LOCKED makes concurrent workers skip a row another
    /// worker is claiming right now instead of waiting for it, so N workers claim N different payouts.
    /// The lease (locked_until) then keeps the payout reserved after this short transaction commits.
    /// </summary>
    public async Task<Guid?> ClaimNextAsync(
        DateTimeOffset now, DateTimeOffset lockedUntil, CancellationToken cancellationToken)
    {
        var claimed = await db.Database.SqlQuery<Guid>($"""
            UPDATE payouts
               SET locked_until = {lockedUntil}, attempts = attempts + 1
             WHERE id = (
                   SELECT id FROM payouts
                    WHERE status = 'Pending'
                      AND next_attempt_at <= {now}
                      AND (locked_until IS NULL OR locked_until < {now})
                    ORDER BY next_attempt_at
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);

        return claimed.Count == 0 ? null : claimed[0];
    }
}
