using Wallet.Domain;

namespace Wallet.UnitTests;

public class LedgerTransactionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static Account Customer(string currency = "INR") => Account.OpenCustomer(Guid.NewGuid(), "Asha", currency, Now);

    private static Account Funded(long balance, string currency = "INR")
    {
        var account = Customer(currency);
        LedgerTransaction.Deposit(account, balance, Now);
        return account;
    }

    [Fact]
    public void Deposit_credits_the_account_and_debits_external_funds()
    {
        var account = Customer();

        var transaction = LedgerTransaction.Deposit(account, 50_000, Now);

        Assert.Equal(50_000, account.Balance);
        Assert.Equal(TransactionType.Deposit, transaction.Type);
        Assert.Contains(transaction.Entries, e => e.AccountId == account.Id && e.Amount == 50_000);
        Assert.Contains(transaction.Entries,
            e => e.AccountId == Currencies.ExternalAccountId("INR") && e.Amount == -50_000);
    }

    [Fact]
    public void Withdraw_debits_the_account()
    {
        var account = Funded(10_000);

        LedgerTransaction.Withdraw(account, 4_000, Now);

        Assert.Equal(6_000, account.Balance);
    }

    [Fact]
    public void Withdraw_of_the_whole_balance_leaves_zero()
    {
        var account = Funded(10_000);

        LedgerTransaction.Withdraw(account, 10_000, Now);

        Assert.Equal(0, account.Balance);
    }

    [Fact]
    public void Withdraw_more_than_balance_throws_and_leaves_balance_unchanged()
    {
        var account = Funded(10_000);

        var ex = Assert.Throws<InsufficientFundsException>(() => LedgerTransaction.Withdraw(account, 10_001, Now));

        Assert.Equal("insufficient-funds", ex.Code);
        Assert.Equal(10_000, account.Balance);
    }

    [Fact]
    public void Transfer_moves_money_between_accounts()
    {
        var from = Funded(10_000);
        var to = Customer();

        var transaction = LedgerTransaction.Transfer(from, to, 2_500, Now);

        Assert.Equal(7_500, from.Balance);
        Assert.Equal(2_500, to.Balance);
        Assert.Equal(2, transaction.Entries.Count);
    }

    [Fact]
    public void Failed_transfer_changes_neither_balance()
    {
        var from = Funded(1_000);
        var to = Funded(500);

        Assert.Throws<InsufficientFundsException>(() => LedgerTransaction.Transfer(from, to, 1_001, Now));

        Assert.Equal(1_000, from.Balance);
        Assert.Equal(500, to.Balance);
    }

    [Theory]
    [InlineData(TransactionType.Deposit)]
    [InlineData(TransactionType.Withdrawal)]
    [InlineData(TransactionType.Transfer)]
    public void Every_transaction_is_balanced(TransactionType type)
    {
        var from = Funded(10_000);
        var to = Customer();

        var transaction = type switch
        {
            TransactionType.Deposit => LedgerTransaction.Deposit(to, 1_234, Now),
            TransactionType.Withdrawal => LedgerTransaction.Withdraw(from, 1_234, Now),
            _ => LedgerTransaction.Transfer(from, to, 1_234, Now),
        };

        Assert.Equal(0, transaction.Entries.Sum(e => e.Amount));
        Assert.All(transaction.Entries, e => Assert.Equal(transaction.Id, e.TransactionId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Non_positive_amounts_are_rejected(long amount)
    {
        var account = Funded(10_000);

        var ex = Assert.Throws<DomainException>(() => LedgerTransaction.Deposit(account, amount, Now));

        Assert.Equal("invalid-amount", ex.Code);
    }

    [Fact]
    public void Transfer_to_the_same_account_is_rejected()
    {
        var account = Funded(10_000);

        var ex = Assert.Throws<DomainException>(() => LedgerTransaction.Transfer(account, account, 100, Now));

        Assert.Equal("same-account", ex.Code);
    }

    [Fact]
    public void Transfer_across_currencies_is_rejected()
    {
        var inr = Funded(10_000, "INR");
        var usd = Customer("USD");

        var ex = Assert.Throws<DomainException>(() => LedgerTransaction.Transfer(inr, usd, 100, Now));

        Assert.Equal("currency-mismatch", ex.Code);
        Assert.Equal(10_000, inr.Balance);
    }

    [Fact]
    public void System_accounts_cannot_be_used_directly()
    {
        var external = Account.OpenSystem(Currencies.ExternalAccountId("INR"), "INR", Now);

        var ex = Assert.Throws<DomainException>(() => LedgerTransaction.Withdraw(external, 100, Now));

        Assert.Equal("invalid-account", ex.Code);
    }
}
