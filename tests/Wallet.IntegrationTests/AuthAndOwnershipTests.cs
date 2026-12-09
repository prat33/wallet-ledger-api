using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Wallet.Api.Realtime;
using Wallet.Application.Accounts;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AuthAndOwnershipTests(WalletApiFactory factory)
{
    private readonly HttpClient _anonymous = factory.CreateClient();

    [Theory]
    [InlineData("GET", "/api/accounts")]
    [InlineData("POST", "/api/accounts")]
    [InlineData("POST", "/api/transfers")]
    [InlineData("GET", "/api/auth/me")]
    public async Task Requests_without_a_token_are_rejected(string method, string path)
    {
        var response = await _anonymous.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_forged_token_is_rejected()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/accounts");
        request.Headers.Authorization = new("Bearer", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl");

        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Users_can_sign_up_and_sign_in_with_any_email_case()
    {
        var email = $"Asha.{Guid.NewGuid():N}@Example.test";
        var registered = await _anonymous.PostAsJsonAsync("/api/auth/register",
            new { email, displayName = "Asha", password = "a long enough password" });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);

        var login = await _anonymous.PostAsJsonAsync("/api/auth/login",
            new { email = email.ToUpperInvariant(), password = "a long enough password" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(email.ToLowerInvariant(), body.GetProperty("user").GetProperty("email").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("accessToken").GetString()));
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_fail_the_same_way()
    {
        var api = WalletClient.Create(factory);
        var me = await api.GetMeAsync();

        var wrongPassword = await _anonymous.PostAsJsonAsync("/api/auth/login",
            new { email = me.Email, password = "not the password" });
        var unknownEmail = await _anonymous.PostAsJsonAsync("/api/auth/login",
            new { email = $"nobody-{Guid.NewGuid():N}@example.test", password = "not the password" });

        foreach (var response in new[] { wrongPassword, unknownEmail })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var problem = await WalletClient.ReadProblemAsync(response);
            Assert.Equal("invalid-credentials", problem.Extensions["code"]?.ToString());
            Assert.Equal("Email or password is incorrect.", problem.Detail);
        }
    }

    [Fact]
    public async Task An_email_can_only_be_registered_once()
    {
        var api = WalletClient.Create(factory);
        var me = await api.GetMeAsync();

        var again = await _anonymous.PostAsJsonAsync("/api/auth/register",
            new { email = me.Email.ToUpperInvariant(), displayName = "Copy", password = "another password" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("email-taken", (await WalletClient.ReadProblemAsync(again)).Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task Short_passwords_are_refused()
    {
        var response = await _anonymous.PostAsJsonAsync("/api/auth/register",
            new { email = $"short-{Guid.NewGuid():N}@example.test", displayName = "Short", password = "1234567" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Users_see_only_their_own_accounts()
    {
        var asha = WalletClient.Create(factory);
        var ravi = WalletClient.Create(factory);
        var ashas = await asha.OpenAccountAsync();
        await ravi.OpenAccountAsync();

        var list = await asha.Http.GetFromJsonAsync<List<AccountDto>>("/api/accounts", WalletClient.Json);

        Assert.Equal([ashas.Id], list!.Select(a => a.Id));
    }

    [Fact]
    public async Task Another_users_account_looks_like_it_does_not_exist()
    {
        var owner = WalletClient.Create(factory);
        var stranger = WalletClient.Create(factory);
        var account = await owner.OpenFundedAccountAsync(10_000);
        var key = WalletClient.NewKey;

        var responses = new[]
        {
            await stranger.Http.GetAsync($"/api/accounts/{account.Id}"),
            await stranger.Http.GetAsync($"/api/accounts/{account.Id}/transactions"),
            await stranger.Http.GetAsync($"/api/accounts/{account.Id}/notifications"),
            await stranger.WithdrawAsync(account.Id, 100, key()),
            await stranger.DepositAsync(account.Id, 100, key()),
            await stranger.RequestPayoutAsync(account.Id, 100, "ACC-STRANGER", key()),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal(10_000, (await owner.GetAccountAsync(account.Id)).Balance);
    }

    [Fact]
    public async Task Money_can_be_sent_to_anyone_but_only_from_your_own_account()
    {
        var sender = WalletClient.Create(factory);
        var receiver = WalletClient.Create(factory);
        var from = await sender.OpenFundedAccountAsync(5_000);
        var to = await receiver.OpenAccountAsync();

        var paid = await sender.TransferAsync(from.Id, to.Id, 1_500, WalletClient.NewKey());
        var stolen = await receiver.TransferAsync(from.Id, to.Id, 1_500, WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.Created, paid.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stolen.StatusCode);
        Assert.Equal(1_500, (await receiver.GetAccountAsync(to.Id)).Balance);
        Assert.Equal(3_500, (await sender.GetAccountAsync(from.Id)).Balance);
    }

    [Fact]
    public async Task Two_users_can_use_the_same_idempotency_key()
    {
        var asha = WalletClient.Create(factory);
        var ravi = WalletClient.Create(factory);
        var ashas = await asha.OpenAccountAsync();
        var ravis = await ravi.OpenAccountAsync();
        var sharedKey = $"order-{Guid.NewGuid():N}";

        var first = await asha.DepositAsync(ashas.Id, 700, sharedKey);
        var second = await ravi.DepositAsync(ravis.Id, 900, sharedKey);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(900, (await ravi.GetAccountAsync(ravis.Id)).Balance);
    }

    [Fact]
    public async Task Dashboards_can_only_watch_their_own_accounts()
    {
        var owner = WalletClient.Create(factory);
        var stranger = WalletClient.Create(factory);
        var account = await owner.OpenAccountAsync();
        var token = await stranger.GetTokenAsync();

        await using var connection = Connect(() => Task.FromResult<string?>(token));
        await connection.StartAsync();

        var error = await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("Watch", account.Id));
        Assert.Contains("was not found", error.Message);
    }

    [Fact]
    public async Task The_hub_refuses_connections_without_a_token()
    {
        await using var connection = Connect(() => Task.FromResult<string?>(null));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => connection.StartAsync());
        Assert.Contains("401", error.Message);
    }

    [Fact]
    public async Task Health_endpoints_are_public_and_report_the_database()
    {
        var live = await _anonymous.GetAsync("/health/live");
        var ready = await _anonymous.GetAsync("/health/ready");
        var body = await ready.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", body.GetProperty("checks").GetProperty("postgres").GetProperty("status").GetString());
    }

    private HubConnection Connect(Func<Task<string?>> token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, WalletHub.Path.TrimStart('/')), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.AccessTokenProvider = token;
            })
            .Build();
}
