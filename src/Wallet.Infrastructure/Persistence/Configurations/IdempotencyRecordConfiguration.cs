using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wallet.Application.Idempotency;

namespace Wallet.Infrastructure.Persistence.Configurations;

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("idempotency_records");

        // The primary key is the uniqueness guarantee: two concurrent requests with the same key
        // cannot both commit, whatever the application code does.
        builder.HasKey(r => r.Key);
        builder.Property(r => r.Key).HasMaxLength(IdempotencyRecord.MaxKeyLength);
        builder.Property(r => r.Fingerprint).HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(r => r.ResponseJson).HasColumnType("jsonb").IsRequired();
    }
}
