using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Wallet.Application.Accounts;
using Wallet.Application.Ledger;
using Wallet.Application.Notifications;
using Wallet.Application.Payouts;

namespace Wallet.IntegrationTests.Infrastructure;

/// <summary>Thin typed wrapper over HttpClient so tests read as API calls.</summary>
public sealed class WalletClient(HttpClient http)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public HttpClient Http => http;

    public async Task<AccountDto> OpenAccountAsync(string currency = "INR", string owner = "Test owner")
    {
        var response = await http.PostAsJsonAsync("/api/accounts", new { ownerName = owner, currency });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountDto>(Json))!;
    }

    public async Task<AccountDto> OpenFundedAccountAsync(long balance, string currency = "INR")
    {
        var account = await OpenAccountAsync(currency);
        var response = await DepositAsync(account.Id, balance, NewKey());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await GetAccountAsync(account.Id);
    }

    public async Task<AccountDto> GetAccountAsync(Guid id) =>
        (await http.GetFromJsonAsync<AccountDto>($"/api/accounts/{id}", Json))!;

    public Task<HttpResponseMessage> DepositAsync(Guid accountId, long amount, string? key) =>
        PostAsync($"/api/accounts/{accountId}/deposits", new { amount }, key);

    public Task<HttpResponseMessage> WithdrawAsync(Guid accountId, long amount, string? key) =>
        PostAsync($"/api/accounts/{accountId}/withdrawals", new { amount }, key);

    public Task<HttpResponseMessage> TransferAsync(Guid from, Guid to, long amount, string? key) =>
        PostAsync("/api/transfers", new { fromAccountId = from, toAccountId = to, amount }, key);

    public Task<HttpResponseMessage> RequestPayoutAsync(Guid accountId, long amount, string destination, string? key) =>
        PostAsync($"/api/accounts/{accountId}/payouts", new { amount, destination }, key);

    public async Task<PayoutDto> GetPayoutAsync(Guid id) =>
        (await http.GetFromJsonAsync<PayoutDto>($"/api/payouts/{id}", Json))!;

    public async Task<IReadOnlyList<NotificationDto>> GetNotificationsAsync(Guid accountId) =>
        (await http.GetFromJsonAsync<List<NotificationDto>>($"/api/accounts/{accountId}/notifications", Json))!;

    /// <summary>
    /// What a well-behaved client does: on 409 it retries with the SAME idempotency key, so the
    /// operation still happens at most once.
    /// </summary>
    public static async Task<HttpResponseMessage> RetryOnConflictAsync(Func<Task<HttpResponseMessage>> send)
    {
        for (var attempt = 1; ; attempt++)
        {
            var response = await send();
            if (response.StatusCode != HttpStatusCode.Conflict || attempt == 30)
                return response;
            await Task.Delay(Random.Shared.Next(10, 50));
        }
    }

    public static string NewKey() => Guid.NewGuid().ToString();

    public static async Task<TransactionDto> ReadTransactionAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<TransactionDto>(Json))!;

    public static async Task<ProblemDetails> ReadProblemAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json))!;

    private Task<HttpResponseMessage> PostAsync(string url, object body, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return http.SendAsync(request);
    }
}
