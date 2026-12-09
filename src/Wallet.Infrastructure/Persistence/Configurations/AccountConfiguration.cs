using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wallet.Domain;

namespace Wallet.Infrastructure.Persistence.Configurations;

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    private static readonly DateTimeOffset SeedDate = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public void Configure(EntityTypeBuilder<Account> builder)
    {
        // Last line of defence: even if application code had a bug, PostgreSQL refuses to store
        // a negative balance on a customer account.
        builder.ToTable("accounts", t => t.HasCheckConstraint(
            "ck_accounts_customer_balance_non_negative", "type = 'System' OR balance >= 0"));

        builder.HasKey(a => a.Id);
        builder.Property(a => a.OwnerName).HasMaxLength(Account.MaxOwnerNameLength).IsRequired();
        builder.Property(a => a.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(a => a.Type).HasConversion<string>().HasMaxLength(20);

        // Customer accounts belong to a user; system accounts have no owner.
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => a.OwnerId);

        // A uint marked as row version maps to PostgreSQL's built-in xmin column. EF adds
        // "WHERE xmin = @original" to every UPDATE; zero rows affected means a concurrent change.
        builder.Property(a => a.Version).IsRowVersion();

        // Two system accounts per supported currency, created by migrations.
        builder.HasData(Currencies.Supported.SelectMany(currency => new[]
        {
            SystemAccount(Currencies.ExternalAccountId(currency), $"External funds ({currency})", currency),
            SystemAccount(Currencies.InTransitAccountId(currency), $"Payouts in transit ({currency})", currency),
        }));
    }

    private static object SystemAccount(Guid id, string name, string currency) => new
    {
        Id = id,
        OwnerName = name,
        Currency = currency,
        Type = AccountType.System,
        Balance = 0L,
        CreatedAt = SeedDate,
    };
}
