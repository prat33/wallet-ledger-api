namespace Wallet.Domain;

public enum PayoutStatus
{
    /// <summary>Funds are reserved; the outside bank has not given a final answer yet.</summary>
    Pending = 1,

    /// <summary>The bank accepted the payout and the reserved funds were settled.</summary>
    Completed = 2,

    /// <summary>The bank rejected the payout and the reserved funds were refunded.</summary>
    Reversed = 3,
}

/// <summary>
/// A transfer to a bank account outside the system: a multi-step operation that can be
/// interrupted at any point (process crash, network failure, deploy).
///
/// The row itself is the recovery log. Step 1 (reserve funds) commits with the payout row in
/// one transaction. Step 2 (call the bank) happens outside any DB transaction. Step 3
/// (settle or reverse) commits with the status change. A worker that finds a Pending payout,
/// for whatever reason, simply repeats step 2. That is safe because the bank call is idempotent
/// on the payout id, so it then finishes step 3.
/// </summary>
public sealed class Payout
{
    public const int MaxDestinationLength = 100;

    private Payout()
    {
        Currency = null!;
        Destination = null!;
    }

    private Payout(Account account, long amount, string destination, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        AccountId = account.Id;
        Currency = account.Currency;
        Amount = amount;
        Destination = destination;
        Status = PayoutStatus.Pending;
        NextAttemptAt = now;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }
    public string Currency { get; private set; }
    public long Amount { get; private set; }

    /// <summary>Where the bank should send the money, e.g. an account number or UPI id.</summary>
    public string Destination { get; private set; }

    public PayoutStatus Status { get; private set; }

    /// <summary>How many times a worker has picked this payout up. Incremented when it is claimed.</summary>
    public int Attempts { get; private set; }

    /// <summary>Earliest time a worker may pick the payout up again (retry backoff).</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>
    /// Lease: while it is in the future, one worker owns the payout. If that worker dies, the lease
    /// simply runs out and another worker picks the payout up. Nobody has to detect the crash.
    /// </summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    public string? BankReference { get; private set; }
    public string? FailureReason { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    /// <summary>Step 1: create the payout and move the money into the in-transit account.</summary>
    public static (Payout Payout, LedgerTransaction Reservation) Request(
        Account account, long amount, string destination, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(destination) || destination.Length > MaxDestinationLength)
            throw new DomainException("invalid-destination",
                $"Destination is required and must be at most {MaxDestinationLength} characters.");

        var reservation = LedgerTransaction.ReservePayout(account, amount, now);
        return (new Payout(account, amount, destination.Trim(), now), reservation);
    }

    /// <summary>Step 3, success: the bank confirmed. The money leaves the system.</summary>
    public LedgerTransaction Complete(string bankReference, DateTimeOffset now)
    {
        EnsurePending();
        Status = PayoutStatus.Completed;
        BankReference = bankReference;
        Finish(now);
        return LedgerTransaction.SettlePayout(Currency, Amount, now);
    }

    /// <summary>Step 3, compensation: the bank definitively refused. The customer gets the money back.</summary>
    public LedgerTransaction Reverse(Account account, string reason, DateTimeOffset now)
    {
        EnsurePending();
        if (account.Id != AccountId)
            throw new InvalidOperationException("A payout can only be refunded to the account it came from.");

        Status = PayoutStatus.Reversed;
        FailureReason = reason;
        Finish(now);
        return LedgerTransaction.ReversePayout(account, Amount, now);
    }

    /// <summary>
    /// The bank could not be reached or did not answer. We don't know whether the money was sent,
    /// so we never refund here: we try again later, and the idempotent bank call gives a definite answer.
    /// </summary>
    public void ScheduleRetry(string error, TimeSpan delay, DateTimeOffset now)
    {
        EnsurePending();
        LastError = error;
        NextAttemptAt = now + delay;
        LockedUntil = null;
        UpdatedAt = now;
    }

    private void Finish(DateTimeOffset now)
    {
        LockedUntil = null;
        UpdatedAt = now;
    }

    private void EnsurePending()
    {
        if (Status != PayoutStatus.Pending)
            throw new DomainException("payout-not-pending", $"Payout {Id} is already {Status}.");
    }
}
