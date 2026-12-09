using System.Net;
using Microsoft.EntityFrameworkCore;
using Wallet.IntegrationTests.Infrastructure;

namespace Wallet.IntegrationTests;

/// <summary>
/// The tests that matter most for a wallet: many requests hitting the same accounts at once
/// must never lose an update, create money, or drive a balance below zero.
/// </summary>
[Collection(ApiCollection.Name)]
public class ConcurrencyTests(WalletApiFactory factory)
{
    private readonly WalletClient _api = WalletClient.Create(factory);

    [Fact]
    public async Task Parallel_transfers_from_one_account_lose_no_updates()
    {
        const int transfers = 50;
        const long amount = 100;
        var from = await _api.OpenFundedAccountAsync(1_000_000);
        var to = await _api.OpenAccountAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, transfers).Select(_ =>
        {
            var key = WalletClient.NewKey();
            return WalletClient.RetryOnConflictAsync(() => _api.TransferAsync(from.Id, to.Id, amount, key));
        }));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(1_000_000 - transfers * amount, (await _api.GetAccountAsync(from.Id)).Balance);
        Assert.Equal(transfers * amount, (await _api.GetAccountAsync(to.Id)).Balance);
    }

    [Fact]
    public async Task Random_parallel_transfers_keep_the_ledger_consistent()
    {
        const int transfers = 120;
        const long startingBalance = 5_000;
        var accounts = new List<Guid>();
        for (var i = 0; i < 4; i++)
            accounts.Add((await _api.OpenFundedAccountAsync(startingBalance)).Id);

        // Random amounts large enough that some transfers must fail with insufficient funds.
        var responses = await Task.WhenAll(Enumerable.Range(0, transfers).Select(_ =>
        {
            var from = accounts[Random.Shared.Next(accounts.Count)];
            var to = accounts.Where(a => a != from).ElementAt(Random.Shared.Next(accounts.Count - 1));
            var amount = Random.Shared.Next(1, 3_000);
            var key = WalletClient.NewKey();
            return WalletClient.RetryOnConflictAsync(() => _api.TransferAsync(from, to, amount, key));
        }));

        Assert.All(responses, r => Assert.Contains(r.StatusCode,
            new[] { HttpStatusCode.Created, HttpStatusCode.UnprocessableEntity }));

        var balances = await Task.WhenAll(accounts.Select(_api.GetAccountAsync));

        // 1. Money was moved, never created or destroyed.
        Assert.Equal(startingBalance * accounts.Count, balances.Sum(b => b.Balance));
        // 2. No account went negative.
        Assert.All(balances, b => Assert.True(b.Balance >= 0));
        // 3. Each cached balance equals the sum of that account's ledger entries.
        foreach (var account in balances)
        {
            var ledgerSum = await factory.QueryDbAsync(db =>
                db.Entries.Where(e => e.AccountId == account.Id).SumAsync(e => e.Amount));
            Assert.Equal(account.Balance, ledgerSum);
        }
        // 4. Every transaction in the whole ledger is balanced, so all entries sum to zero.
        Assert.Equal(0, await factory.QueryDbAsync(db => db.Entries.SumAsync(e => e.Amount)));
        Assert.Equal(0, await factory.QueryDbAsync(db => db.Entries
            .GroupBy(e => e.TransactionId)
            .CountAsync(g => g.Sum(e => e.Amount) != 0)));
    }
}
