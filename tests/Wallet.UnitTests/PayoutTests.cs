using Wallet.Application.Notifications;
using Wallet.Domain;

namespace Wallet.UnitTests;

public class PayoutTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    private static Account Funded(long balance)
    {
        var account = Account.OpenCustomer(Guid.NewGuid(), "Asha", "INR", Now);
        LedgerTransaction.Deposit(account, balance, Now);
        return account;
    }

    [Fact]
    public void Request_reserves_funds_in_the_in_transit_account()
    {
        var account = Funded(10_000);

        var (payout, reservation) = Payout.Request(account, 4_000, "ACC-1", Now);

        Assert.Equal(PayoutStatus.Pending, payout.Status);
        Assert.Equal(6_000, account.Balance);
        Assert.Equal(TransactionType.PayoutReserved, reservation.Type);
        Assert.Contains(reservation.Entries, e => e.AccountId == Currencies.InTransitAccountId("INR") && e.Amount == 4_000);
        Assert.Equal(0, reservation.Entries.Sum(e => e.Amount));
    }

    [Fact]
    public void Request_cannot_overdraw()
    {
        var account = Funded(1_000);

        Assert.Throws<InsufficientFundsException>(() => Payout.Request(account, 1_001, "ACC-1", Now));
        Assert.Equal(1_000, account.Balance);
    }

    [Fact]
    public void Complete_moves_the_reservation_to_external_funds()
    {
        var (payout, _) = Payout.Request(Funded(10_000), 4_000, "ACC-1", Now);

        var settlement = payout.Complete("FB-1", Now);

        Assert.Equal(PayoutStatus.Completed, payout.Status);
        Assert.Equal("FB-1", payout.BankReference);
        Assert.Equal(TransactionType.PayoutSettled, settlement.Type);
        Assert.Contains(settlement.Entries, e => e.AccountId == Currencies.InTransitAccountId("INR") && e.Amount == -4_000);
        Assert.Contains(settlement.Entries, e => e.AccountId == Currencies.ExternalAccountId("INR") && e.Amount == 4_000);
    }

    [Fact]
    public void Reverse_refunds_the_customer()
    {
        var account = Funded(10_000);
        var (payout, _) = Payout.Request(account, 4_000, "ACC-1", Now);

        var refund = payout.Reverse(account, "closed", Now);

        Assert.Equal(PayoutStatus.Reversed, payout.Status);
        Assert.Equal(10_000, account.Balance);
        Assert.Equal(TransactionType.PayoutReversed, refund.Type);
        Assert.Equal(0, refund.Entries.Sum(e => e.Amount));
    }

    [Fact]
    public void A_finished_payout_cannot_be_finished_again()
    {
        var account = Funded(10_000);
        var (payout, _) = Payout.Request(account, 4_000, "ACC-1", Now);
        payout.Complete("FB-1", Now);

        Assert.Equal("payout-not-pending", Assert.Throws<DomainException>(() => payout.Complete("FB-2", Now)).Code);
        Assert.Throws<DomainException>(() => payout.Reverse(account, "late", Now));
    }

    [Fact]
    public void Refund_goes_only_to_the_original_account()
    {
        var (payout, _) = Payout.Request(Funded(10_000), 4_000, "ACC-1", Now);

        Assert.Throws<InvalidOperationException>(() => payout.Reverse(Account.OpenCustomer(Guid.NewGuid(), "Ravi", "INR", Now), "closed", Now));
    }

    [Fact]
    public void Retry_keeps_the_payout_pending_and_delays_it()
    {
        var (payout, _) = Payout.Request(Funded(10_000), 4_000, "ACC-1", Now);

        payout.ScheduleRetry("503", TimeSpan.FromSeconds(4), Now);

        Assert.Equal(PayoutStatus.Pending, payout.Status);
        Assert.Equal(Now.AddSeconds(4), payout.NextAttemptAt);
        Assert.Equal("503", payout.LastError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Destination_is_required(string destination)
    {
        var ex = Assert.Throws<DomainException>(() => Payout.Request(Funded(10_000), 100, destination, Now));
        Assert.Equal("invalid-destination", ex.Code);
    }

    [Theory]
    [InlineData(TransactionType.Deposit, 50_000, "Deposited 500.00 INR")]
    [InlineData(TransactionType.Transfer, 12_550, "Received 125.50 INR")]
    [InlineData(TransactionType.Transfer, -12_550, "Sent 125.50 INR")]
    [InlineData(TransactionType.PayoutReversed, 4_000, "Payout of 40.00 INR was rejected and refunded")]
    public void Notification_text_formats_minor_units(TransactionType type, long amount, string expected) =>
        Assert.Equal(expected, NotificationProjector.Describe(type, amount, "INR"));
}
