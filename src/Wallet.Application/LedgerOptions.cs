namespace Wallet.Application;

public sealed class LedgerOptions
{
    public const string SectionName = "Ledger";

    /// <summary>How many times a money-moving request is attempted before a concurrency conflict is returned as 409.</summary>
    public int MaxConcurrencyAttempts { get; set; } = 5;
}
