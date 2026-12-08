using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Wallet.Application.Abstractions;

namespace Wallet.Infrastructure.Caching;

/// <summary>
/// One shared Redis connection per process (ConnectionMultiplexer is designed to be shared).
/// If no "Redis" connection string is configured, Redis features switch off and the API still works.
/// </summary>
public sealed class RedisConnection(IConfiguration configuration, ILogger<RedisConnection> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ConnectionMultiplexer? _multiplexer;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration.GetConnectionString("Redis"));

    public async Task<IDatabase?> GetDatabaseAsync()
    {
        if (!IsConfigured)
            return null;
        if (_multiplexer is not null)
            return _multiplexer.GetDatabase();

        await _gate.WaitAsync();
        try
        {
            if (_multiplexer is null)
            {
                var options = ConfigurationOptions.Parse(configuration.GetConnectionString("Redis")!);
                // Keep retrying in the background instead of failing startup when Redis is briefly down.
                options.AbortOnConnectFail = false;
                _multiplexer = await ConnectionMultiplexer.ConnectAsync(options);
                logger.LogInformation("Connected to Redis");
            }

            return _multiplexer.GetDatabase();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_multiplexer is not null)
            await _multiplexer.DisposeAsync();
    }
}

internal sealed class RedisIdempotencyCache(RedisConnection redis, ILogger<RedisIdempotencyCache> logger)
    : IIdempotencyCache
{
    // Long enough to cover any realistic client retry window.
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    public async Task<CachedResponse?> GetAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var db = await redis.GetDatabaseAsync();
            if (db is null)
                return null;

            var value = await db.StringGetAsync(CacheKey(key));
            return value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<CachedResponse>(value.ToString());
        }
        catch (Exception ex) when (ex is RedisException or JsonException)
        {
            // Fail open: the database still has the authoritative record.
            logger.LogWarning(ex, "Idempotency cache read failed; falling back to the database");
            return null;
        }
    }

    public async Task SetAsync(string key, CachedResponse response, CancellationToken cancellationToken)
    {
        try
        {
            var db = await redis.GetDatabaseAsync();
            if (db is not null)
                await db.StringSetAsync(CacheKey(key), JsonSerializer.Serialize(response), Ttl);
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Idempotency cache write failed");
        }
    }

    private static RedisKey CacheKey(string key) => $"idem:{key}";
}

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Money-moving requests allowed per client per window.</summary>
    public int PermitLimit { get; set; } = 60;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Prefix for Redis keys, so environments sharing a Redis don't share counters.</summary>
    public string KeyPrefix { get; set; } = "rl";
}

/// <summary>
/// Fixed-window counter in Redis, shared by every API instance. ASP.NET Core's built-in rate
/// limiter keeps its counters in each process's memory, so with 3 instances a client would get 3x
/// the limit; a shared counter fixes that.
/// </summary>
internal sealed class RedisRateLimiter(
    RedisConnection redis,
    IOptions<RateLimitingOptions> options,
    TimeProvider clock,
    ILogger<RedisRateLimiter> logger) : IRateLimiter
{
    // INCR and setting the expiry must happen together, or a crash in between leaves a counter that
    // never expires. A Lua script runs atomically inside Redis.
    private const string IncrementScript = """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then redis.call('PEXPIRE', KEYS[1], ARGV[1]) end
        return count
        """;

    public async Task<RateLimitDecision> AcquireAsync(string partition, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var windowMs = (long)settings.Window.TotalMilliseconds;
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var windowStart = nowMs - nowMs % windowMs;
        var retryAfter = TimeSpan.FromMilliseconds(windowStart + windowMs - nowMs);

        try
        {
            var db = await redis.GetDatabaseAsync();
            if (db is null)
                return new RateLimitDecision(true, settings.PermitLimit, settings.PermitLimit, TimeSpan.Zero);

            var key = $"{settings.KeyPrefix}:{partition}:{windowStart}";
            var count = (long)await db.ScriptEvaluateAsync(IncrementScript, [key], [windowMs]);
            var remaining = (int)Math.Max(0, settings.PermitLimit - count);
            return new RateLimitDecision(count <= settings.PermitLimit, settings.PermitLimit, remaining, retryAfter);
        }
        catch (RedisException ex)
        {
            // Fail open: losing rate limiting for a while is better than refusing every payment.
            logger.LogWarning(ex, "Rate limiter unavailable; allowing the request");
            return new RateLimitDecision(true, settings.PermitLimit, settings.PermitLimit, TimeSpan.Zero);
        }
    }
}
