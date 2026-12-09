using Wallet.Application.Idempotency;
using Wallet.Domain;

namespace Wallet.UnitTests;

public class AccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void New_customer_account_starts_at_zero()
    {
        var account = Account.OpenCustomer(Guid.NewGuid(), "  Asha  ", "INR", Now);

        Assert.Equal(0, account.Balance);
        Assert.Equal("Asha", account.OwnerName);
        Assert.Equal(AccountType.Customer, account.Type);
        Assert.NotEqual(Guid.Empty, account.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Owner_name_is_required(string ownerName)
    {
        var ex = Assert.Throws<DomainException>(() => Account.OpenCustomer(Guid.NewGuid(), ownerName, "INR", Now));

        Assert.Equal("invalid-owner", ex.Code);
    }

    [Fact]
    public void Unsupported_currency_is_rejected()
    {
        var ex = Assert.Throws<DomainException>(() => Account.OpenCustomer(Guid.NewGuid(), "Asha", "JPY", Now));

        Assert.Equal("unsupported-currency", ex.Code);
    }

    [Fact]
    public void Fingerprint_is_stable_and_sensitive_to_every_argument()
    {
        var id = Guid.NewGuid();

        var original = IdempotentExecutor.Fingerprint("deposit", id, 100L);

        Assert.Equal(original, IdempotentExecutor.Fingerprint("deposit", id, 100L));
        Assert.NotEqual(original, IdempotentExecutor.Fingerprint("deposit", id, 101L));
        Assert.NotEqual(original, IdempotentExecutor.Fingerprint("withdraw", id, 100L));
    }
}
