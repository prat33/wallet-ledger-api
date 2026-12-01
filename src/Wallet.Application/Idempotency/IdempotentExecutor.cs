using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Common;

namespace Wallet.Application.Idempotency;

/// <summary>
/// Runs a money-moving operation exactly once per idempotency key, and retries it when an
/// optimistic concurrency conflict shows that another request changed the same account first.
/// </summary>
public sealed class IdempotentExecutor(IWalletDbContext db, TimeProvider clock, IOptions<LedgerOptions> options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T> ExecuteAsync<T>(
        string key, string fingerprint, Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        var maxAttempts = options.Value.MaxConcurrencyAttempts;

        for (var attempt = 1; ; attempt++)
        {
            // Each attempt starts clean: re-read the key and the accounts, never reuse stale entities.
            db.ResetTracking();

            var existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(r => r.Key == key, cancellationToken);
            if (existing is not null)
                return Replay<T>(existing, key, fingerprint);

            // Domain errors (insufficient funds, unknown account) escape from here unrecorded.
            // Nothing was written, so a later retry with the same key may legitimately succeed.
            var result = await operation();

            db.IdempotencyRecords.Add(new IdempotencyRecord(
                key, fingerprint, JsonSerializer.Serialize(result, Json), clock.GetUtcNow()));

            try
            {
                // One SaveChanges = one database transaction: balances, entries and the key together.
                await db.SaveChangesAsync(cancellationToken);
                return result;
            }
            catch (DuplicateIdempotencyKeyException) when (attempt < maxAttempts)
            {
                // A concurrent request with the same key won. Loop: the next read finds its record.
            }
            catch (ConcurrencyConflictException) when (attempt < maxAttempts)
            {
                // Someone updated one of our accounts after we read it. Back off a little, with
                // jitter so competing requests don't retry in lockstep, then start over.
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(5, 25) * attempt), cancellationToken);
            }
        }
    }

    /// <summary>Builds a stable fingerprint of an operation and its arguments.</summary>
    public static string Fingerprint(string operation, params object[] parts)
    {
        var text = operation + "|" + string.Join("|", parts);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static T Replay<T>(IdempotencyRecord record, string key, string fingerprint)
    {
        if (record.Fingerprint != fingerprint)
            throw new IdempotencyKeyReusedException(key);

        return JsonSerializer.Deserialize<T>(record.ResponseJson, Json)
               ?? throw new InvalidOperationException($"Stored response for key '{key}' is empty.");
    }
}
