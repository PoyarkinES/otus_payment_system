using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence.Configurations;

public sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("IdempotencyKeys");
        builder.HasKey(record => new { record.FromUserId, record.Key });
        builder.Property(record => record.FromUserId).ValueGeneratedNever();
        builder.Property(record => record.Key).HasMaxLength(200).IsRequired();
        builder.Property(record => record.RequestHash).HasMaxLength(64).IsRequired();
        builder.Property(record => record.State).HasConversion<int>().IsRequired();
        builder.Property(record => record.TransferId);
        builder.Property(record => record.HttpStatus).IsRequired();
        builder.Property(record => record.ResponseBody).HasColumnType("text");
        builder.Property(record => record.ErrorCode).HasMaxLength(100);
        builder.Property(record => record.CreatedAt).HasColumnType("timestamptz").IsRequired();
        builder.Property(record => record.UpdatedAt).HasColumnType("timestamptz").IsRequired();
        builder.Property(record => record.ExpiresAt).HasColumnType("timestamptz").IsRequired();
        builder.HasIndex(record => record.ExpiresAt);
    }
}
