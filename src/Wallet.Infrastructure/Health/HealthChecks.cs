using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wallet.Infrastructure.Caching;
using Wallet.Infrastructure.Messaging;

namespace Wallet.Infrastructure.Health;

/// <summary>Tag for the checks that decide whether an instance should receive traffic.</summary>
public static class HealthTags
{
    public const string Ready = "ready";
}

/// <summary>
/// Redis only speeds things up (idempotency cache) and rate-limits; the API fails open without
/// it. So an unreachable Redis makes the instance Degraded, not Unhealthy, and traffic keeps flowing.
/// </summary>
internal sealed class RedisHealthCheck(RedisConnection redis) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        if (!redis.IsConfigured)
            return HealthCheckResult.Healthy("Not configured");

        try
        {
            var database = await redis.GetDatabaseAsync();
            var latency = await database!.PingAsync().WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            return HealthCheckResult.Healthy($"Ping {latency.TotalMilliseconds:F0} ms");
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Redis is unreachable", ex);
        }
    }
}

/// <summary>
/// The outbox keeps every event in PostgreSQL until RabbitMQ takes it, so a RabbitMQ outage
/// delays notifications and live updates but loses nothing: Degraded, not Unhealthy.
/// </summary>
internal sealed class RabbitMqHealthCheck(RabbitMqConnection rabbit) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        if (!rabbit.IsConfigured)
            return HealthCheckResult.Healthy("Not configured");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var connection = await rabbit.GetAsync(timeout.Token);
            return connection.IsOpen
                ? HealthCheckResult.Healthy()
                : new HealthCheckResult(context.Registration.FailureStatus, "Connection is closed");
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "RabbitMQ is unreachable", ex);
        }
    }
}
