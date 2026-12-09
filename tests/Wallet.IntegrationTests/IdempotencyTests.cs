using System.Net;
using Microsoft.EntityFrameworkCore;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

[Collection(ApiCollection.Name)]
public class IdempotencyTests(WalletApiFactory factory)
{
    private readonly WalletClient _api = WalletClient.Create(factory);

    [Fact]
    public async Task Retrying_with_the_same_key_replays_the_result_without_moving_money_again()
    {
        var account = await _api.OpenAccountAsync();
        var key = WalletClient.NewKey();

        var first = await _api.DepositAsync(account.Id, 7_000, key);
        var retry = await _api.DepositAsync(account.Id, 7_000, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal((await WalletClient.ReadTransactionAsync(first)).Id,
            (await WalletClient.ReadTransactionAsync(retry)).Id);
        Assert.Equal(7_000, (await _api.GetAccountAsync(account.Id)).Balance);
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_request_returns_422()
    {
        var account = await _api.OpenAccountAsync();
        var key = WalletClient.NewKey();
        await _api.DepositAsync(account.Id, 7_000, key);

        var response = await _api.DepositAsync(account.Id, 9_999, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("idempotency-key-reused",
            (await WalletClient.ReadProblemAsync(response)).Extensions["code"]?.ToString());
        Assert.Equal(7_000, (await _api.GetAccountAsync(account.Id)).Balance);
    }

    [Fact]
    public async Task A_failed_request_is_not_remembered_so_a_later_retry_can_succeed()
    {
        var account = await _api.OpenAccountAsync();
        var key = WalletClient.NewKey();

        var tooEarly = await _api.WithdrawAsync(account.Id, 500, key);
        await _api.DepositAsync(account.Id, 1_000, WalletClient.NewKey());
        var retried = await _api.WithdrawAsync(account.Id, 500, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooEarly.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        Assert.Equal(500, (await _api.GetAccountAsync(account.Id)).Balance);
    }

    [Fact]
    public async Task The_same_key_sent_concurrently_moves_money_exactly_once()
    {
        var account = await _api.OpenAccountAsync();
        var key = WalletClient.NewKey();

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            WalletClient.RetryOnConflictAsync(() => _api.DepositAsync(account.Id, 2_500, key))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var ids = await Task.WhenAll(responses.Select(WalletClient.ReadTransactionAsync));
        Assert.Single(ids.Select(t => t.Id).Distinct());
        Assert.Equal(2_500, (await _api.GetAccountAsync(account.Id)).Balance);
        Assert.Equal(1, await factory.QueryDbAsync(db => db.Entries.CountAsync(e => e.AccountId == account.Id)));
    }
}
