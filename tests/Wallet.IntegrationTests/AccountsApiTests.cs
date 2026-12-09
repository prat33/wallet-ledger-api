using System.Net;
using System.Net.Http.Json;
using Wallet.Application.Accounts;
using Wallet.Domain;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AccountsApiTests(WalletApiFactory factory)
{
    private readonly WalletClient _api = WalletClient.Create(factory);

    [Fact]
    public async Task Open_then_get_returns_a_zero_balance_account()
    {
        var opened = await _api.OpenAccountAsync("USD", "Ravi");

        var fetched = await _api.GetAccountAsync(opened.Id);

        Assert.Equal("Ravi", fetched.OwnerName);
        Assert.Equal("USD", fetched.Currency);
        Assert.Equal(0, fetched.Balance);
    }

    [Fact]
    public async Task Unknown_account_returns_404_problem_details()
    {
        var response = await _api.Http.GetAsync($"/api/accounts/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task System_accounts_are_not_exposed()
    {
        var response = await _api.Http.GetAsync($"/api/accounts/{Currencies.ExternalAccountId("INR")}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_body_returns_400_validation_problem()
    {
        var response = await _api.Http.PostAsJsonAsync("/api/accounts", new { ownerName = "", currency = "inr" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("OwnerName", body);
        Assert.Contains("Currency", body);
    }

    [Fact]
    public async Task Unsupported_currency_returns_422_with_code()
    {
        var response = await _api.Http.PostAsJsonAsync("/api/accounts", new { ownerName = "Asha", currency = "JPY" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await WalletClient.ReadProblemAsync(response);
        Assert.Equal("unsupported-currency", problem.Extensions["code"]?.ToString());
    }

    [Fact]
    public async Task History_is_paged_newest_first()
    {
        var account = await _api.OpenAccountAsync();
        for (var i = 1; i <= 5; i++)
            await _api.DepositAsync(account.Id, i * 100, WalletClient.NewKey());

        var page1 = await _api.Http.GetFromJsonAsync<PagedResult<HistoryItemDto>>(
            $"/api/accounts/{account.Id}/transactions?page=1&pageSize=2", WalletClient.Json);
        var page3 = await _api.Http.GetFromJsonAsync<PagedResult<HistoryItemDto>>(
            $"/api/accounts/{account.Id}/transactions?page=3&pageSize=2", WalletClient.Json);

        Assert.Equal(5, page1!.TotalCount);
        Assert.Equal([500L, 400L], page1.Items.Select(i => i.Amount));
        Assert.Equal([100L], page3!.Items.Select(i => i.Amount));
        Assert.All(page1.Items, i => Assert.Equal(TransactionType.Deposit, i.Type));
    }

    [Fact]
    public async Task Page_size_over_the_limit_is_rejected()
    {
        var account = await _api.OpenAccountAsync();

        var response = await _api.Http.GetAsync($"/api/accounts/{account.Id}/transactions?pageSize=500");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
