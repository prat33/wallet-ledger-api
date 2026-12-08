namespace Wallet.Application.Payouts;

public sealed class PayoutOptions
{
    public const string SectionName = "Payouts";

    /// <summary>How long a worker owns a payout. A crashed worker's payouts become available again after this.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>First retry delay after the bank was unreachable; doubles per attempt.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the worker sleeps when no payout is due.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Test-only fault injection: make the worker hang at a chosen point so a test can kill the
    /// process exactly there. Always <see cref="PayoutFault.None"/> outside tests.
    /// </summary>
    public PayoutFault FaultInjection { get; set; } = PayoutFault.None;
}

public enum PayoutFault
{
    None,

    /// <summary>Hang after claiming the payout, before calling the bank.</summary>
    HangBeforeBankCall,

    /// <summary>Hang after the bank accepted the payout, before recording the result.</summary>
    HangAfterBankCall,
}
