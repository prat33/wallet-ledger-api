using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Api.Realtime;
using Wallet.Application.Realtime;
using Wallet.Domain;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

[Collection(ApiCollection.Name)]
public class RealtimeTests(WalletApiFactory factory)
{
    private readonly WalletClient _api = WalletClient.Create(factory);

    [Fact]
    public async Task Watching_an_unknown_account_is_refused()
    {
        await using var dashboard = await ConnectAsync();

        var error = await Assert.ThrowsAsync<HubException>(() => dashboard.Connection.InvokeAsync("Watch", Guid.NewGuid()));
        Assert.Contains("was not found", error.Message);
    }

    [Fact]
    public async Task Updates_reach_only_the_connections_watching_that_account()
    {
        var watched = await _api.OpenAccountAsync();
        var other = await _api.OpenAccountAsync();
        await using var dashboard = await ConnectAsync();
        await dashboard.Connection.InvokeAsync("Watch", watched.Id);

        var hub = factory.Services.GetRequiredService<IHubContext<WalletHub, IWalletClient>>();
        await hub.Clients.Group(WalletHub.GroupFor(other.Id)).AccountUpdated(Update(other.Id, 1));
        await hub.Clients.Group(WalletHub.GroupFor(watched.Id)).AccountUpdated(Update(watched.Id, 2));

        // Messages on one connection arrive in order, so the first one received proves the
        // update for the unwatched account was never sent here.
        var received = await dashboard.NextAsync();
        Assert.Equal(watched.Id, received.AccountId);
        Assert.Equal(TransactionType.Deposit, received.Type);
    }

    [RequiresRabbitMqFact]
    public async Task A_deposit_is_pushed_to_the_dashboard_through_RabbitMQ()
    {
        var account = await _api.OpenAccountAsync();
        await using var dashboard = await ConnectAsync();
        await dashboard.Connection.InvokeAsync("Watch", account.Id);

        await _api.DepositAsync(account.Id, 4_200, WalletClient.NewKey());

        var update = await dashboard.NextAsync();
        Assert.Equal(account.Id, update.AccountId);
        Assert.Equal(4_200, update.Amount);
        Assert.Equal(4_200, update.Balance);
        Assert.Equal("Deposited 42.00 INR", update.Text);
    }

    private static AccountUpdate Update(Guid accountId, long amount) =>
        new(accountId, Guid.NewGuid(), TransactionType.Deposit, amount, amount, "INR", "test", DateTimeOffset.UtcNow);

    private async Task<Dashboard> ConnectAsync()
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, WalletHub.Path.TrimStart('/')), o =>
            {
                // The in-memory test server supports long polling; browsers use WebSockets.
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.AccessTokenProvider = async () => await _api.GetTokenAsync();
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();

        var dashboard = new Dashboard(connection);
        await connection.StartAsync();
        return dashboard;
    }

    private sealed class Dashboard : IAsyncDisposable
    {
        private readonly Channel<AccountUpdate> _updates = Channel.CreateUnbounded<AccountUpdate>();

        public Dashboard(HubConnection connection)
        {
            Connection = connection;
            connection.On<AccountUpdate>(nameof(IWalletClient.AccountUpdated), u => _updates.Writer.TryWrite(u));
        }

        public HubConnection Connection { get; }

        public async Task<AccountUpdate> NextAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await _updates.Reader.ReadAsync(timeout.Token);
        }

        public ValueTask DisposeAsync() => Connection.DisposeAsync();
    }
}
