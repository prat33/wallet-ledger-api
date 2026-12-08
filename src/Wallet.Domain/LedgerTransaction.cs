namespace Wallet.Domain;

public enum TransactionType
{
    Deposit = 1,
    Withdrawal = 2,
    Transfer = 3,

    /// <summary>Customer → payouts in transit: money set aside while an outside bank processes the payout.</summary>
    PayoutReserved = 4,

    /// <summary>Payouts in transit → external funds: the bank confirmed, the money has left the system.</summary>
    PayoutSettled = 5,

    /// <summary>Payouts in transit → customer: the bank rejected the payout, the reservation is refunded.</summary>
    PayoutReversed = 6,
}

/// <summary>
/// One business operation (deposit, withdrawal, transfer or a payout step) and its ledger entries.
/// Double-entry rule: the entries of a transaction always sum to zero, so money is only ever
/// moved between accounts, never created or destroyed.
/// </summary>
public sealed class LedgerTransaction
{
    private readonly List<LedgerEntry> _entries = [];

    private LedgerTransaction()
    {
        Currency = null!;
    }

    private LedgerTransaction(TransactionType type, string currency, long amount, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        Type = type;
        Currency = currency;
        Amount = amount;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public TransactionType Type { get; private set; }
    public string Currency { get; private set; }

    /// <summary>The amount moved, in minor units. Always positive; direction lives on the entries.</summary>
    public long Amount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyList<LedgerEntry> Entries => _entries;

    /// <summary>Money arrives from outside: external funds account → customer account.</summary>
    public static LedgerTransaction Deposit(Account account, long amount, DateTimeOffset now)
    {
        var transaction = Create(TransactionType.Deposit, account, amount, now);
        transaction.Post(
            new Leg(account.Id, account, amount),
            new Leg(Currencies.ExternalAccountId(account.Currency), null, -amount));
        return transaction;
    }

    /// <summary>Money leaves the system: customer account → external funds account.</summary>
    public static LedgerTransaction Withdraw(Account account, long amount, DateTimeOffset now)
    {
        var transaction = Create(TransactionType.Withdrawal, account, amount, now);
        transaction.Post(
            new Leg(account.Id, account, -amount),
            new Leg(Currencies.ExternalAccountId(account.Currency), null, amount));
        return transaction;
    }

    public static LedgerTransaction Transfer(Account from, Account to, long amount, DateTimeOffset now)
    {
        if (from.Id == to.Id)
            throw new DomainException("same-account", "Cannot transfer to the same account.");
        if (from.Currency != to.Currency)
            throw new DomainException("currency-mismatch",
                $"Cannot transfer {from.Currency} to an account held in {to.Currency}.");
        if (from.Type != AccountType.Customer || to.Type != AccountType.Customer)
            throw new DomainException("invalid-account", "Transfers are only allowed between customer accounts.");

        var transaction = Create(TransactionType.Transfer, from, amount, now);
        transaction.Post(new Leg(from.Id, from, -amount), new Leg(to.Id, to, amount));
        return transaction;
    }

    // The three payout steps are internal: only Payout creates them, so a payout's money can only
    // move along Reserved → Settled or Reserved → Reversed.

    internal static LedgerTransaction ReservePayout(Account account, long amount, DateTimeOffset now)
    {
        var transaction = Create(TransactionType.PayoutReserved, account, amount, now);
        transaction.Post(
            new Leg(account.Id, account, -amount),
            new Leg(Currencies.InTransitAccountId(account.Currency), null, amount));
        return transaction;
    }

    internal static LedgerTransaction SettlePayout(string currency, long amount, DateTimeOffset now)
    {
        var transaction = Create(TransactionType.PayoutSettled, currency, amount, now);
        transaction.Post(
            new Leg(Currencies.InTransitAccountId(currency), null, -amount),
            new Leg(Currencies.ExternalAccountId(currency), null, amount));
        return transaction;
    }

    internal static LedgerTransaction ReversePayout(Account account, long amount, DateTimeOffset now)
    {
        var transaction = Create(TransactionType.PayoutReversed, account, amount, now);
        transaction.Post(
            new Leg(Currencies.InTransitAccountId(account.Currency), null, -amount),
            new Leg(account.Id, account, amount));
        return transaction;
    }

    private static LedgerTransaction Create(TransactionType type, Account account, long amount, DateTimeOffset now)
    {
        if (account.Type != AccountType.Customer)
            throw new DomainException("invalid-account", "Only customer accounts can be used directly.");

        return Create(type, account.Currency, amount, now);
    }

    private static LedgerTransaction Create(TransactionType type, string currency, long amount, DateTimeOffset now)
    {
        if (amount <= 0)
            throw new DomainException("invalid-amount", "Amount must be greater than zero.");

        return new LedgerTransaction(type, currency, amount, now);
    }

    /// <summary>
    /// One side of a transaction. <see cref="Account"/> is the loaded account whose cached balance must
    /// change, or null for a system account, which keeps no cached balance.
    /// </summary>
    private readonly record struct Leg(Guid AccountId, Account? Account, long Amount);

    /// <summary>
    /// Writes both legs. The debit is applied first, so an insufficient-funds failure throws before
    /// any balance has changed.
    /// </summary>
    private void Post(Leg first, Leg second)
    {
        if (first.Amount + second.Amount != 0)
            throw new InvalidOperationException("Ledger legs must sum to zero.");

        foreach (var leg in new[] { first, second }.OrderBy(l => l.Amount))
        {
            leg.Account?.Apply(leg.Amount);
            _entries.Add(new LedgerEntry(Id, leg.AccountId, leg.Amount, CreatedAt));
        }
    }
}

/// <summary>One line in the ledger: a signed amount against one account. Positive = credit, negative = debit.</summary>
public sealed class LedgerEntry
{
    private LedgerEntry()
    {
    }

    internal LedgerEntry(Guid transactionId, Guid accountId, long amount, DateTimeOffset createdAt)
    {
        TransactionId = transactionId;
        AccountId = accountId;
        Amount = amount;
        CreatedAt = createdAt;
    }

    /// <summary>Database-generated, increasing. Used as a stable sort key for history.</summary>
    public long Id { get; private set; }

    public Guid TransactionId { get; private set; }
    public Guid AccountId { get; private set; }
    public long Amount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
