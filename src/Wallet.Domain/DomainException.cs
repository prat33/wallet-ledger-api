namespace Wallet.Domain;

/// <summary>
/// A business rule was broken. <see cref="Code"/> is a stable, machine-readable identifier
/// that the API returns to clients, so they never have to parse the message text.
/// </summary>
public class DomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class InsufficientFundsException(Guid accountId, long balance, long requested)
    : DomainException("insufficient-funds",
        $"Account {accountId} has balance {balance}, which is less than the requested {requested}.");
