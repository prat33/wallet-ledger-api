using System.Net;
using Wallet.Domain;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

[Collection(ApiCollection.Name)]
public class LedgerApiTests(WalletApiFactory factory)
{
    private readonly WalletClient _api = WalletClient.Create(factory);

    [Fact]
    public async Task Deposit_withdraw_and_transfer_update_balances()
    {
        var a = await _api.OpenAccountAsync();
        var b = await _api.OpenAccountAsync();

        Assert.Equal(HttpStatusCode.Created, (await _api.DepositAsync(a.Id, 10_000, WalletClient.NewKey())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _api.WithdrawAsync(a.Id, 1_500, WalletClient.NewKey())).StatusCode);
        var transfer = await _api.TransferAsync(a.Id, b.Id, 2_500, WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.Created, transfer.StatusCode);
        var transaction = await WalletClient.ReadTransactionAsync(transfer);
        Assert.Equal(TransactionType.Transfer, transaction.Type);
        Assert.Equal(0, transaction.Entries.Sum(e => e.Amount));
        Assert.Equal(6_000, (await _api.GetAccountAsync(a.Id)).Balance);
        Assert.Equal(2_500, (await _api.GetAccountAsync(b.Id)).Balance);
    }

    [Fact]
    public async Task Overdraft_returns_422_and_moves_nothing()
    {
        var a = await _api.OpenFundedAccountAsync(1_000);
        var b = await _api.OpenAccountAsync();

        var response = await _api.TransferAsync(a.Id, b.Id, 1_001, WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("insufficient-funds", (await WalletClient.ReadProblemAsync(response)).Extensions["code"]?.ToString());
        Assert.Equal(1_000, (await _api.GetAccountAsync(a.Id)).Balance);
        Assert.Equal(0, (await _api.GetAccountAsync(b.Id)).Balance);
    }

    [Fact]
    public async Task Transfer_across_currencies_returns_422()
    {
        var inr = await _api.OpenFundedAccountAsync(1_000, "INR");
        var usd = await _api.OpenAccountAsync("USD");

        var response = await _api.TransferAsync(inr.Id, usd.Id, 100, WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("currency-mismatch", (await WalletClient.ReadProblemAsync(response)).Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task Transfer_to_unknown_account_returns_404()
    {
        var a = await _api.OpenFundedAccountAsync(1_000);

        var response = await _api.TransferAsync(a.Id, Guid.NewGuid(), 100, WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Missing_idempotency_key_returns_400()
    {
        var a = await _api.OpenAccountAsync();

        var response = await _api.DepositAsync(a.Id, 100, key: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, (await _api.GetAccountAsync(a.Id)).Balance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Non_positive_amount_returns_400(long amount)
    {
        var a = await _api.OpenAccountAsync();

        var response = await _api.DepositAsync(a.Id, amount, WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
