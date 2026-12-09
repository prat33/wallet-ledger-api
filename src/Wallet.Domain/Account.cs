namespace Wallet.Domain;

public enum AccountType
{
    /// <summary>A user's wallet. Its balance can never go below zero.</summary>
    Customer = 1,

    /// <summary>
    /// The bank-side "external funds" account for one currency. It has no cached balance:
    /// every deposit and withdrawal touches it, so updating one row for it would turn it into a
    /// hot spot that every request fights over. Its balance is derived from its entries instead.
    /// </summary>
    System = 2,
}

public sealed class Account
{
    public const int MaxOwnerNameLength = 200;

    // Used by EF Core when materialising rows.
    private Account()
    {
        OwnerName = null!;
        Currency = null!;
    }

    private Account(Guid id, Guid? ownerId, string ownerName, string currency, AccountType type,
        DateTimeOffset createdAt)
    {
        Id = id;
        OwnerId = ownerId;
        OwnerName = ownerName;
        Currency = currency;
        Type = type;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    /// <summary>The user who owns a customer account. Null for system accounts, which nobody owns.</summary>
    public Guid? OwnerId { get; private set; }

    /// <summary>Name shown on the account (it may differ from the user's own name, e.g. "Savings").</summary>
    public string OwnerName { get; private set; }
    public string Currency { get; private set; }
    public AccountType Type { get; private set; }

    /// <summary>Cached balance in minor units (paise, cents). The ledger entries are the source of truth.</summary>
    public long Balance { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Optimistic concurrency token. Infrastructure maps it to PostgreSQL's xmin system column,
    /// which changes on every update, so a stale write is detected and rejected.
    /// </summary>
    public uint Version { get; private set; }

    public bool IsOwnedBy(Guid userId) => Type == AccountType.Customer && OwnerId == userId;

    public static Account OpenCustomer(Guid ownerId, string ownerName, string currency, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(ownerName))
            throw new DomainException("invalid-owner", "Owner name is required.");
        if (ownerName.Length > MaxOwnerNameLength)
            throw new DomainException("invalid-owner", $"Owner name must be at most {MaxOwnerNameLength} characters.");
        if (!Currencies.IsSupported(currency))
            throw new DomainException("unsupported-currency", $"Currency '{currency}' is not supported.");

        return new Account(Guid.CreateVersion7(now), ownerId, ownerName.Trim(), currency, AccountType.Customer, now);
    }

    public static Account OpenSystem(Guid id, string currency, DateTimeOffset createdAt) =>
        new(id, null, $"External funds ({currency})", currency, AccountType.System, createdAt);

    /// <summary>
    /// Applies one ledger leg to the cached balance. Only <see cref="LedgerTransaction"/> calls this,
    /// so a balance can never change without a matching, balanced set of entries.
    /// </summary>
    internal void Apply(long amount)
    {
        if (Type == AccountType.System)
            return;

        if (Balance + amount < 0)
            throw new InsufficientFundsException(Id, Balance, -amount);

        Balance += amount;
    }
}
