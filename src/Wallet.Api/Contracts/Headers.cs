namespace Wallet.Api.Contracts;

public static class Headers
{
    /// <summary>
    /// Required on every money-moving request. The client generates it (a UUID is ideal) and
    /// sends the same value when it retries, so a retried request never moves money twice.
    /// </summary>
    public const string IdempotencyKey = "Idempotency-Key";
}
