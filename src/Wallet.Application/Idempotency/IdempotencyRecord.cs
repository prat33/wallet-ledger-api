namespace Wallet.Application.Idempotency;

/// <summary>
/// Remembers the result of a money-moving request. It is written in the same database
/// transaction as the ledger entries, so either both exist or neither does: a client retry
/// after a timeout can never move money twice.
/// </summary>
public sealed class IdempotencyRecord
{
    /// <summary>Longest key a client may send.</summary>
    public const int MaxClientKeyLength = 100;

    /// <summary>Stored keys are scoped to a user ("{userId:N}:{client key}"), so two users can't collide.</summary>
    public const int MaxKeyLength = MaxClientKeyLength + 33;

    private IdempotencyRecord()
    {
        Key = null!;
        Fingerprint = null!;
        ResponseJson = null!;
    }

    public IdempotencyRecord(string key, string fingerprint, string responseJson, DateTimeOffset createdAt)
    {
        Key = key;
        Fingerprint = fingerprint;
        ResponseJson = responseJson;
        CreatedAt = createdAt;
    }

    public string Key { get; private set; }

    /// <summary>SHA-256 of the operation and its arguments, used to detect a key reused for a different request.</summary>
    public string Fingerprint { get; private set; }

    public string ResponseJson { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
