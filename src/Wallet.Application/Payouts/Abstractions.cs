namespace Wallet.Application.Payouts;

/// <summary>What we ask the outside bank to do. <see cref="PayoutId"/> doubles as the bank's idempotency key.</summary>
public sealed record PayoutInstruction(Guid PayoutId, long Amount, string Currency, string Destination);

/// <summary>A definite answer from the bank.</summary>
public abstract record PayoutOutcome
{
    public sealed record Accepted(string BankReference) : PayoutOutcome;

    public sealed record Rejected(string Reason) : PayoutOutcome;
}

/// <summary>
/// The outside bank. Implementations must be idempotent on <see cref="PayoutInstruction.PayoutId"/>:
/// sending the same payout twice must move money once and return the same answer.
/// </summary>
public interface IPayoutProvider
{
    /// <exception cref="PayoutProviderUnavailableException">No definite answer (timeout, 5xx, network).</exception>
    Task<PayoutOutcome> SendAsync(PayoutInstruction instruction, CancellationToken cancellationToken);
}

/// <summary>The bank could not be reached or gave no definite answer. The payout may or may not have been sent.</summary>
public sealed class PayoutProviderUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>Hands out pending payouts to workers, one at a time, under a lease.</summary>
public interface IPayoutQueue
{
    /// <summary>
    /// Atomically picks one due payout that nobody holds, sets its lease to <paramref name="lockedUntil"/>
    /// and increments its attempt count. Returns null when nothing is due.
    /// </summary>
    Task<Guid?> ClaimNextAsync(DateTimeOffset now, DateTimeOffset lockedUntil, CancellationToken cancellationToken);
}
