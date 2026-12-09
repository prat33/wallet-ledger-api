using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Messaging;
using Wallet.Application.Notifications;
using Wallet.Domain;
using Wallet.Infrastructure.Caching;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

[Collection(ApiCollection.Name)]
public class EventsAndCachingTests(WalletApiFactory factory)
{
    private readonly WalletClient _api = WalletClient.Create(factory);

    [RequiresRabbitMqFact]
    public async Task Transactions_flow_through_the_outbox_and_RabbitMQ_into_notifications()
    {
        var a = await _api.OpenAccountAsync();
        var b = await _api.OpenAccountAsync();
        await _api.DepositAsync(a.Id, 50_000, WalletClient.NewKey());
        await _api.TransferAsync(a.Id, b.Id, 12_550, WalletClient.NewKey());

        var forA = await Eventually.GetAsync(() => _api.GetNotificationsAsync(a.Id), n => n.Count == 2);
        var forB = await Eventually.GetAsync(() => _api.GetNotificationsAsync(b.Id), n => n.Count == 1);

        Assert.Equal(["Sent 125.50 INR", "Deposited 500.00 INR"], forA.Select(n => n.Text));
        Assert.Equal("Received 125.50 INR", forB.Single().Text);
        Assert.Equal(0, await factory.QueryDbAsync(db => db.OutboxMessages.CountAsync(m =>
            m.PublishedAt == null && m.OccurredAt < DateTimeOffset.UtcNow.AddSeconds(-10))));
    }

    [Fact]
    public async Task Every_ledger_transaction_writes_an_outbox_event_in_the_same_commit()
    {
        var account = await _api.OpenAccountAsync();
        var response = await _api.DepositAsync(account.Id, 700, WalletClient.NewKey());
        var transaction = await WalletClient.ReadTransactionAsync(response);

        var events = await factory.QueryDbAsync(db => db.OutboxMessages
            .Where(m => m.Type == TransactionPosted.EventType)
            .OrderByDescending(m => m.OccurredAt).Take(50).ToListAsync());

        Assert.Contains(events, m => m.Payload.Contains(transaction.Id.ToString()));
    }

    [Fact]
    public async Task A_duplicated_message_is_projected_only_once()
    {
        var account = await _api.OpenAccountAsync();
        var messageId = Guid.NewGuid();
        var posted = new TransactionPosted(Guid.NewGuid(), TransactionType.Deposit, "INR", 100, DateTimeOffset.UtcNow,
            [new PostedEntry(account.Id, 100, 100), new PostedEntry(Currencies.ExternalAccountId("INR"), -100, null)]);

        async Task<bool> Deliver()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<NotificationProjector>()
                .ProjectAsync(messageId, posted, CancellationToken.None);
        }

        Assert.True(await Deliver());
        Assert.False(await Deliver());
        Assert.Single(await _api.GetNotificationsAsync(account.Id));
    }

    [RequiresRedisFact]
    public async Task Successful_results_are_cached_in_Redis_for_fast_replays()
    {
        var account = await _api.OpenAccountAsync();
        var key = WalletClient.NewKey();

        var first = await WalletClient.ReadTransactionAsync(await _api.DepositAsync(account.Id, 900, key));
        var me = await _api.GetMeAsync();
        // Stored keys are scoped to the user, so another user's identical key can't collide.
        var cached = await (await factory.Services.GetRequiredService<RedisConnection>().GetDatabaseAsync())!
            .StringGetAsync($"idem:{me.Id:N}:{key}");
        var replay = await WalletClient.ReadTransactionAsync(await _api.DepositAsync(account.Id, 900, key));

        Assert.True(cached.HasValue);
        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(900, (await _api.GetAccountAsync(account.Id)).Balance);
    }

    [RequiresRedisFact]
    public async Task Money_moving_requests_are_rate_limited_per_client()
    {
        using var limited = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimiting:PermitLimit", "3");
            b.UseSetting("RateLimiting:Window", "00:01:00");
            b.UseSetting("RateLimiting:KeyPrefix", $"rl-test-{Guid.NewGuid():N}");
        });
        var api = WalletClient.Create(limited);
        var account = await api.OpenAccountAsync();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
            statuses.Add((await api.DepositAsync(account.Id, 100, WalletClient.NewKey())).StatusCode);
        var blocked = await api.DepositAsync(account.Id, 100, WalletClient.NewKey());

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Created,
            HttpStatusCode.TooManyRequests], statuses);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.NotNull(blocked.Headers.RetryAfter);
        Assert.Equal("rate-limited", (await WalletClient.ReadProblemAsync(blocked)).Extensions["code"]?.ToString());
        // Reads are not money-moving and are never limited.
        Assert.Equal(300, (await api.GetAccountAsync(account.Id)).Balance);
    }
}
