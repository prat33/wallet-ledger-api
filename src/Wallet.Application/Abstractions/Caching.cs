namespace Wallet.Application.Abstractions;

/// <summary>A stored result of a money-moving request, keyed by idempotency key.</summary>
public sealed record CachedResponse(string Fingerprint, string ResponseJson);

/// <summary>
/// A fast front for idempotency records (Redis). It is only an optimisation: the database row
/// written with the ledger entries stays the source of truth. If the cache is down or empty, the
/// executor falls back to the database, so a cache failure can never cause a double payment.
/// Implementations swallow their own errors and report a miss.
/// </summary>
public interface IIdempotencyCache
{
    Task<CachedResponse?> GetAsync(string key, CancellationToken cancellationToken);
    Task SetAsync(string key, CachedResponse response, CancellationToken cancellationToken);
}

public sealed class NoIdempotencyCache : IIdempotencyCache
{
    public Task<CachedResponse?> GetAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<CachedResponse?>(null);

    public Task SetAsync(string key, CachedResponse response, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

public sealed record RateLimitDecision(bool Allowed, int Limit, int Remaining, TimeSpan RetryAfter);

/// <summary>Distributed rate limiter: all API instances share one counter per client.</summary>
public interface IRateLimiter
{
    Task<RateLimitDecision> AcquireAsync(string partition, CancellationToken cancellationToken);
}
