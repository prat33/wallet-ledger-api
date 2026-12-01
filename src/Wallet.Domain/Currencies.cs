namespace Wallet.Domain;

/// <summary>
/// The currencies the ledger supports. Each one has a fixed "external funds" system account
/// that is the other side of every deposit and withdrawal, so even money entering or leaving
/// the system is recorded as a balanced double entry.
/// </summary>
public static class Currencies
{
    private static readonly Dictionary<string, Guid> ExternalAccounts = new()
    {
        ["INR"] = Guid.Parse("00000000-0000-0000-0000-000000000001"),
        ["USD"] = Guid.Parse("00000000-0000-0000-0000-000000000002"),
        ["EUR"] = Guid.Parse("00000000-0000-0000-0000-000000000003"),
        ["GBP"] = Guid.Parse("00000000-0000-0000-0000-000000000004"),
    };

    public static IReadOnlyCollection<string> Supported => ExternalAccounts.Keys;

    public static bool IsSupported(string currency) => ExternalAccounts.ContainsKey(currency);

    public static Guid ExternalAccountId(string currency) =>
        ExternalAccounts.TryGetValue(currency, out var id)
            ? id
            : throw new DomainException("unsupported-currency", $"Currency '{currency}' is not supported.");
}
