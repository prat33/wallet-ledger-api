namespace Wallet.Domain;

/// <summary>
/// The currencies the ledger supports. Each currency has two fixed system accounts:
/// <list type="bullet">
/// <item><b>External funds</b>: the other side of every deposit and withdrawal, so even money
/// entering or leaving the system is recorded as a balanced double entry.</item>
/// <item><b>Payouts in transit</b>: holds money reserved for a payout to an outside bank while
/// the bank has not confirmed it yet.</item>
/// </list>
/// </summary>
public static class Currencies
{
    private static readonly Dictionary<string, (Guid External, Guid InTransit)> SystemAccounts = new()
    {
        ["INR"] = (Guid.Parse("00000000-0000-0000-0000-000000000001"), Guid.Parse("00000000-0000-0000-0000-000000000011")),
        ["USD"] = (Guid.Parse("00000000-0000-0000-0000-000000000002"), Guid.Parse("00000000-0000-0000-0000-000000000012")),
        ["EUR"] = (Guid.Parse("00000000-0000-0000-0000-000000000003"), Guid.Parse("00000000-0000-0000-0000-000000000013")),
        ["GBP"] = (Guid.Parse("00000000-0000-0000-0000-000000000004"), Guid.Parse("00000000-0000-0000-0000-000000000014")),
    };

    public static IReadOnlyCollection<string> Supported => SystemAccounts.Keys;

    public static bool IsSupported(string currency) => SystemAccounts.ContainsKey(currency);

    public static Guid ExternalAccountId(string currency) => Lookup(currency).External;

    public static Guid InTransitAccountId(string currency) => Lookup(currency).InTransit;

    private static (Guid External, Guid InTransit) Lookup(string currency) =>
        SystemAccounts.TryGetValue(currency, out var ids)
            ? ids
            : throw new DomainException("unsupported-currency", $"Currency '{currency}' is not supported.");
}
