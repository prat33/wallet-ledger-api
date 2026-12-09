using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Payouts;
using Wallet.Domain;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

/// <summary>
/// Payouts are the multi-step operation: reserve funds, call the outside bank, then settle or refund.
/// These tests prove that every path ends in a correct final state, including a worker killed mid-way.
/// </summary>
[Collection(ApiCollection.Name)]
public class PayoutRecoveryTests(WalletApiFactory factory)
{
    private readonly WalletClient _api = WalletClient.Create(factory);

    [Fact]
    public async Task Requesting_a_payout_reserves_the_funds_immediately()
    {
        var account = await _api.OpenFundedAccountAsync(10_000);

        var response = await _api.RequestPayoutAsync(account.Id, 4_000, "ACC-1001", WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        Assert.Equal(6_000, (await _api.GetAccountAsync(account.Id)).Balance);
    }

    [Fact]
    public async Task A_payout_larger_than_the_balance_is_refused()
    {
        var account = await _api.OpenFundedAccountAsync(1_000);

        var response = await _api.RequestPayoutAsync(account.Id, 1_001, "ACC-1001", WalletClient.NewKey());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(1_000, (await _api.GetAccountAsync(account.Id)).Balance);
    }

    [Fact]
    public async Task Accepted_payout_is_completed_and_settled()
    {
        var account = await _api.OpenFundedAccountAsync(10_000);
        var payout = await RequestAsync(account.Id, 2_500, "ACC-2001");

        using var worker = await factory.StartPayoutWorkerAsync();
        var done = await WaitForFinalStateAsync(payout.Id);

        Assert.Equal(PayoutStatus.Completed, done.Status);
        Assert.NotNull(done.BankReference);
        Assert.Equal(7_500, (await _api.GetAccountAsync(account.Id)).Balance);
        Assert.Single(await BankRecordsFor(payout.Id));
        await AssertInTransitMatchesPendingPayoutsAsync();
        await worker.StopAsync();
    }

    [Fact]
    public async Task Rejected_payout_is_reversed_and_refunded()
    {
        var account = await _api.OpenFundedAccountAsync(10_000);
        var payout = await RequestAsync(account.Id, 2_500, "REJECT-closed-account");

        using var worker = await factory.StartPayoutWorkerAsync();
        var done = await WaitForFinalStateAsync(payout.Id);

        Assert.Equal(PayoutStatus.Reversed, done.Status);
        Assert.Equal("Destination account is closed", done.FailureReason);
        Assert.Equal(10_000, (await _api.GetAccountAsync(account.Id)).Balance);
        await AssertInTransitMatchesPendingPayoutsAsync();
        await worker.StopAsync();
    }

    [Fact]
    public async Task Bank_outages_are_retried_until_a_definite_answer()
    {
        var account = await _api.OpenFundedAccountAsync(10_000);
        var payout = await RequestAsync(account.Id, 1_000, "FLAKY-ACC-3001");

        using var worker = await factory.StartPayoutWorkerAsync();
        var done = await WaitForFinalStateAsync(payout.Id);

        // The bank answered 503 twice, then accepted. The money left the system exactly once.
        Assert.Equal(PayoutStatus.Completed, done.Status);
        Assert.Equal(3, done.Attempts);
        Assert.Equal(1, (await BankRecordsFor(payout.Id)).Single().RequestCount);
        Assert.Equal(9_000, (await _api.GetAccountAsync(account.Id)).Balance);
        await worker.StopAsync();
    }

    /// <summary>
    /// The recovery test. A real worker process is killed (no graceful shutdown) at a chosen point.
    /// A fresh worker must then finish the payout: no money lost, none sent twice.
    /// </summary>
    [Theory]
    [InlineData(PayoutFault.HangBeforeBankCall)]
    [InlineData(PayoutFault.HangAfterBankCall)]
    public async Task Payout_interrupted_by_a_killed_worker_is_completed_exactly_once(PayoutFault killPoint)
    {
        var account = await _api.OpenFundedAccountAsync(10_000);
        var payout = await RequestAsync(account.Id, 3_000, $"ACC-KILL-{killPoint}");

        using var doomed = factory.StartWorkerProcess(killPoint);
        try
        {
            if (killPoint == PayoutFault.HangAfterBankCall)
                // The bank has sent the money, but the worker hasn't recorded it yet.
                await Eventually.GetAsync(() => BankRecordsFor(payout.Id), records => records.Count == 1);
            else
                // The worker has claimed the payout but not called the bank yet.
                await Eventually.GetAsync(() => _api.GetPayoutAsync(payout.Id), p => p.Attempts >= 1);
        }
        finally
        {
            doomed.Kill(entireProcessTree: true);
            await doomed.WaitForExitAsync();
        }

        Assert.Equal(PayoutStatus.Pending, (await _api.GetPayoutAsync(payout.Id)).Status);
        Assert.Equal(7_000, (await _api.GetAccountAsync(account.Id)).Balance);

        // A new worker takes over once the dead worker's lease has expired.
        using var recovery = await factory.StartPayoutWorkerAsync();
        var done = await WaitForFinalStateAsync(payout.Id);

        Assert.Equal(PayoutStatus.Completed, done.Status);
        Assert.Equal(7_000, (await _api.GetAccountAsync(account.Id)).Balance);

        // The bank recorded the payout once. If the first worker had already called it, the
        // recovery worker's call was a replay of the same idempotency key.
        var record = Assert.Single(await BankRecordsFor(payout.Id));
        Assert.Equal(killPoint == PayoutFault.HangAfterBankCall ? 2 : 1, record.RequestCount);
        Assert.Equal(record.Reference, done.BankReference);
        await AssertInTransitMatchesPendingPayoutsAsync();
        await recovery.StopAsync();
    }

    private async Task<PayoutDto> RequestAsync(Guid accountId, long amount, string destination)
    {
        var response = await _api.RequestPayoutAsync(accountId, amount, destination, WalletClient.NewKey());
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PayoutDto>(WalletClient.Json))!;
    }

    private Task<PayoutDto> WaitForFinalStateAsync(Guid payoutId) =>
        Eventually.GetAsync(() => _api.GetPayoutAsync(payoutId), p => p.Status != PayoutStatus.Pending);

    private async Task<IReadOnlyList<BankPayoutView>> BankRecordsFor(Guid payoutId) =>
        (await factory.GetBankPayoutsAsync()).Where(p => p.PayoutId == payoutId).ToList();

    /// <summary>
    /// Ledger invariant: the in-transit account holds exactly the money of payouts still pending.
    /// Every finished payout moved its reservation out again, to the bank or back to the customer.
    /// </summary>
    private async Task AssertInTransitMatchesPendingPayoutsAsync()
    {
        var inTransit = Currencies.InTransitAccountId("INR");
        var (ledger, pending) = await factory.QueryDbAsync(async db => (
            await db.Entries.Where(e => e.AccountId == inTransit).SumAsync(e => e.Amount),
            await db.Payouts.Where(p => p.Currency == "INR" && p.Status == PayoutStatus.Pending).SumAsync(p => p.Amount)));
        Assert.Equal(pending, ledger);
    }
}
