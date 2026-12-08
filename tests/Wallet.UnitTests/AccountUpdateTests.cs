using Wallet.Application.Messaging;
using Wallet.Application.Realtime;
using Wallet.Domain;

namespace Wallet.UnitTests;

public class AccountUpdateTests
{
    [Fact]
    public void A_transfer_produces_one_update_per_customer_account_with_signed_amounts()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var posted = new TransactionPosted(Guid.NewGuid(), TransactionType.Transfer, "INR", 2_500,
            DateTimeOffset.UtcNow, [new PostedEntry(from, -2_500, 7_500), new PostedEntry(to, 2_500, 2_500)]);

        var updates = AccountUpdate.From(posted).ToList();

        Assert.Collection(updates,
            u =>
            {
                Assert.Equal((from, -2_500L, 7_500L), (u.AccountId, u.Amount, u.Balance));
                Assert.Equal("Sent 25.00 INR", u.Text);
            },
            u =>
            {
                Assert.Equal((to, 2_500L, 2_500L), (u.AccountId, u.Amount, u.Balance));
                Assert.Equal("Received 25.00 INR", u.Text);
            });
    }

    [Fact]
    public void System_accounts_get_no_update()
    {
        var customer = Guid.NewGuid();
        var posted = new TransactionPosted(Guid.NewGuid(), TransactionType.Deposit, "USD", 100, DateTimeOffset.UtcNow,
            [new PostedEntry(customer, 100, 100), new PostedEntry(Currencies.ExternalAccountId("USD"), -100, null)]);

        Assert.Equal([customer], AccountUpdate.From(posted).Select(u => u.AccountId));
    }
}
