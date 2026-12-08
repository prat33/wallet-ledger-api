using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Wallet.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    /// <summary>AMQP URI, e.g. amqp://guest:guest@localhost:5672. Empty disables messaging.</summary>
    public string? ConnectionString { get; set; }
}

/// <summary>Exchanges and queues. Declared idempotently by every process that uses them.</summary>
public static class RabbitMqTopology
{
    /// <summary>Topic exchange; the routing key is the event type ("transaction.posted").</summary>
    public const string Exchange = "wallet.events";

    /// <summary>Where messages go after a consumer gives up on them, so a poison message can't block a queue.</summary>
    public const string DeadLetterExchange = "wallet.events.dlx";

    public const string NotificationsQueue = "wallet.notifications";
    public const string NotificationsDeadLetterQueue = "wallet.notifications.dlq";

    public static async Task DeclareAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, autoDelete: false,
            cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync(DeadLetterExchange, ExchangeType.Fanout, durable: true, autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(NotificationsQueue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-dead-letter-exchange"] = DeadLetterExchange },
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(NotificationsQueue, Exchange, "transaction.*",
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(NotificationsDeadLetterQueue, durable: true, exclusive: false,
            autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(NotificationsDeadLetterQueue, DeadLetterExchange, string.Empty,
            cancellationToken: cancellationToken);
    }
}

/// <summary>One long-lived connection per process; channels are cheap and created per use.</summary>
public sealed class RabbitMqConnection(IOptions<RabbitMqOptions> options, ILogger<RabbitMqConnection> logger)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.ConnectionString);

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
            return _connection;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
                return _connection;

            var factory = new ConnectionFactory
            {
                Uri = new Uri(options.Value.ConnectionString
                              ?? throw new InvalidOperationException("RabbitMq:ConnectionString is not configured.")),
                // After a network blip, reconnect and re-create channels and consumers automatically.
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
                ClientProvidedName = AppDomain.CurrentDomain.FriendlyName,
            };
            _connection = await factory.CreateConnectionAsync(cancellationToken);
            logger.LogInformation("Connected to RabbitMQ");
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.DisposeAsync();
    }
}

/// <summary>
/// Runs a consumer until cancelled, reconnecting after failures. Each message is acked only after
/// the handler succeeded; a handler exception sends it to the dead-letter queue instead of
/// redelivering it forever.
/// </summary>
public sealed class RabbitMqSubscriber(RabbitMqConnection connection, ILogger<RabbitMqSubscriber> logger)
{
    public delegate Task MessageHandler(Guid messageId, string routingKey, ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken);

    /// <param name="queue">A durable named queue, or null for a private, auto-deleted queue per process.</param>
    /// <param name="bindingKey">Routing key pattern to bind a private queue with (ignored for named queues).</param>
    public async Task RunAsync(string? queue, string bindingKey, MessageHandler handler, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var conn = await connection.GetAsync(stoppingToken);
                await using var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitMqTopology.DeclareAsync(channel, stoppingToken);

                var queueName = queue;
                if (queueName is null)
                {
                    var declared = await channel.QueueDeclareAsync(string.Empty, durable: false, exclusive: true,
                        autoDelete: true, cancellationToken: stoppingToken);
                    queueName = declared.QueueName;
                    await channel.QueueBindAsync(queueName, RabbitMqTopology.Exchange, bindingKey,
                        cancellationToken: stoppingToken);
                }

                // At most 20 unacknowledged messages in flight to this consumer.
                await channel.BasicQosAsync(0, 20, false, stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    try
                    {
                        var messageId = Guid.Parse(delivery.BasicProperties.MessageId
                                                   ?? throw new InvalidOperationException("Message has no id."));
                        await handler(messageId, delivery.RoutingKey, delivery.Body, stoppingToken);
                        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogError(ex, "Handling message from {Queue} failed; dead-lettering it", queueName);
                        await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false,
                            stoppingToken);
                    }
                };

                await channel.BasicConsumeAsync(queueName, autoAck: false, consumer, stoppingToken);
                logger.LogInformation("Consuming from {Queue}", queueName);
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "RabbitMQ consumer failed; reconnecting in 5 seconds");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
