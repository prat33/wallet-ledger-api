using Wallet.Domain;

namespace Wallet.UnitTests;

public class UserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static string FakeHash(string password) => $"hashed:{password.Length}";

    [Fact]
    public void Register_normalizes_the_email_and_stores_only_a_hash()
    {
        var user = User.Register("  Asha.Rao@Example.COM ", " Asha ", "s3cret-pass", FakeHash, Now);

        Assert.Equal("asha.rao@example.com", user.Email);
        Assert.Equal("Asha", user.DisplayName);
        Assert.Equal("hashed:11", user.PasswordHash);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("two@@example.com")]
    [InlineData("Asha <asha@example.com>")]
    [InlineData("")]
    public void Register_rejects_invalid_emails(string email)
    {
        var ex = Assert.Throws<DomainException>(() => User.Register(email, "Asha", "s3cret-pass", FakeHash, Now));
        Assert.Equal("invalid-email", ex.Code);
    }

    [Fact]
    public void Register_rejects_short_passwords()
    {
        var ex = Assert.Throws<DomainException>(() => User.Register("a@example.com", "Asha", "short", FakeHash, Now));
        Assert.Equal("weak-password", ex.Code);
    }

    [Fact]
    public void Only_the_owner_owns_a_customer_account_and_nobody_owns_a_system_account()
    {
        var owner = Guid.NewGuid();
        var account = Account.OpenCustomer(owner, "Asha", "INR", Now);
        var system = Account.OpenSystem(Currencies.ExternalAccountId("INR"), "INR", Now);

        Assert.True(account.IsOwnedBy(owner));
        Assert.False(account.IsOwnedBy(Guid.NewGuid()));
        Assert.False(system.IsOwnedBy(owner));
    }
}
