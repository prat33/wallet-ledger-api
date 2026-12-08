namespace Wallet.IntegrationTests.Infrastructure;

/// <summary>
/// By default every dependency runs in Docker via Testcontainers. On a machine without Docker, set
/// WALLET_TEST_CONNECTION_STRING to an existing PostgreSQL database; optionally also
/// WALLET_TEST_RABBITMQ (amqp URI) and WALLET_TEST_REDIS. Tests needing a service that isn't
/// available are skipped, not failed.
/// </summary>
public static class TestEnvironment
{
    public static string? ExternalDatabase => Get("WALLET_TEST_CONNECTION_STRING");
    public static string? ExternalRabbitMq => Get("WALLET_TEST_RABBITMQ");
    public static string? ExternalRedis => Get("WALLET_TEST_REDIS");

    public static bool DockerMode => ExternalDatabase is null;
    public static bool RabbitMqAvailable => DockerMode || ExternalRabbitMq is not null;
    public static bool RedisAvailable => DockerMode || ExternalRedis is not null;

    private static string? Get(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
}

public sealed class RequiresRabbitMqFactAttribute : FactAttribute
{
    public RequiresRabbitMqFactAttribute()
    {
        if (!TestEnvironment.RabbitMqAvailable)
            Skip = "RabbitMQ not available: run with Docker, or set WALLET_TEST_RABBITMQ.";
    }
}

public sealed class RequiresRedisFactAttribute : FactAttribute
{
    public RequiresRedisFactAttribute()
    {
        if (!TestEnvironment.RedisAvailable)
            Skip = "Redis not available: run with Docker, or set WALLET_TEST_REDIS.";
    }
}

/// <summary>Polls until a condition holds, for things that happen asynchronously (workers, queues).</summary>
public static class Eventually
{
    public static async Task<T> GetAsync<T>(Func<Task<T>> probe, Func<T, bool> done, int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            var value = await probe();
            if (done(value))
                return value;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Condition not met within {timeoutSeconds}s. Last value: {value}");
            await Task.Delay(100);
        }
    }
}
