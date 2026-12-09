using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Auth;
using Wallet.Application.Common;
using Wallet.Application.Messaging;

namespace Wallet.Application.Idempotency;

/// <summary>
/// Runs a money-moving operation exactly once per idempotency key, and retries it when an
/// optimistic concurrency conflict shows that another request changed the same account first.
/// </summary>
public sealed class IdempotentExecutor(
    IWalletDbContext db,
    IIdempotencyCache cache,
    ICurrentUser currentUser,
    TimeProvider clock,
    IOptions<LedgerOptions> options)
{
    public async Task<T> ExecuteAsync<T>(
        string clientKey, string fingerprint, Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        // Keys are per user: two users who happen to pick the same key never see each other's results.
        var key = currentUser.UserId is { } userId ? $"{userId:N}:{clientKey}" : clientKey;

        // Fast path: a retry of a request we've already answered is served from Redis
        // without touching PostgreSQL.
        if (await cache.GetAsync(key, cancellationToken) is { } cached)
            return Replay<T>(cached, clientKey, fingerprint);

        var maxAttempts = options.Value.MaxConcurrencyAttempts;

        for (var attempt = 1; ; attempt++)
        {
            // Each attempt starts clean: re-read the key and the accounts, never reuse stale entities.
            db.ResetTracking();

            var existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(r => r.Key == key, cancellationToken);
            if (existing is not null)
            {
                var stored = new CachedResponse(existing.Fingerprint, existing.ResponseJson);
                await cache.SetAsync(key, stored, cancellationToken);
                return Replay<T>(stored, clientKey, fingerprint);
            }

            // Domain errors (insufficient funds, unknown account) escape from here unrecorded.
            // Nothing was written, so a later retry with the same key may legitimately succeed.
            var result = await operation();
            var responseJson = JsonSerializer.Serialize(result, EventJson.Options);

            db.IdempotencyRecords.Add(new IdempotencyRecord(key, fingerprint, responseJson, clock.GetUtcNow()));

            try
            {
                // One SaveChanges = one database transaction: balances, entries, outbox event and key together.
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DuplicateIdempotencyKeyException) when (attempt < maxAttempts)
            {
                // A concurrent request with the same key won. Loop: the next read finds its record.
                continue;
            }
            catch (ConcurrencyConflictException) when (attempt < maxAttempts)
            {
                // Someone updated one of our accounts after we read it. Back off a little, with
                // jitter so competing requests don't retry in lockstep, then start over.
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(5, 25) * attempt), cancellationToken);
                continue;
            }

            // Only cached after the commit: the cache never holds a result the database doesn't.
            await cache.SetAsync(key, new CachedResponse(fingerprint, responseJson), cancellationToken);
            return result;
        }
    }

    /// <summary>Builds a stable fingerprint of an operation and its arguments.</summary>
    public static string Fingerprint(string operation, params object[] parts)
    {
        var text = operation + "|" + string.Join("|", parts);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static T Replay<T>(CachedResponse stored, string key, string fingerprint)
    {
        if (stored.Fingerprint != fingerprint)
            throw new IdempotencyKeyReusedException(key);

        return JsonSerializer.Deserialize<T>(stored.ResponseJson, EventJson.Options)
               ?? throw new InvalidOperationException($"Stored response for key '{key}' is empty.");
    }
}
