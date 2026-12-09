using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence.Configurations;

public sealed class TransferConfiguration : IEntityTypeConfiguration<Transfer>
{
    public void Configure(EntityTypeBuilder<Transfer> builder)
    {
        builder.ToTable("Transfers");
        builder.HasKey(transfer => transfer.Id);
        builder.Property(transfer => transfer.Id).ValueGeneratedNever();
        builder.Property(transfer => transfer.FromUserId).IsRequired();
        builder.Property(transfer => transfer.ToUserId).IsRequired();
        builder.Property(transfer => transfer.SourceWalletId);
        builder.Property(transfer => transfer.HoldId);
        builder.Property(transfer => transfer.Amount).HasColumnType("numeric(18,4)").IsRequired();
        builder.Property(transfer => transfer.Currency).HasMaxLength(3).IsRequired();
        builder.Property(transfer => transfer.Status).HasConversion<int>().IsRequired();
        builder.Property(transfer => transfer.FailureCode).HasMaxLength(100);
        builder.Property(transfer => transfer.FailureMessage).HasMaxLength(1000);
        builder.Property(transfer => transfer.CreatedAt).HasColumnType("timestamptz").IsRequired();
        builder.Property(transfer => transfer.UpdatedAt).HasColumnType("timestamptz").IsRequired();
        builder.Property(transfer => transfer.CompletedAt).HasColumnType("timestamptz");
        builder.Property(transfer => transfer.Version).IsConcurrencyToken().IsRequired();
        builder.Ignore(transfer => transfer.Events);
        builder.HasIndex(transfer => new { transfer.FromUserId, transfer.CreatedAt });
        builder.ToTable("Transfers", table =>
        {
            table.HasCheckConstraint("CK_Transfers_Amount_Positive", "\"Amount\" > 0");
            table.HasCheckConstraint("CK_Transfers_NotSelfTransfer", "\"FromUserId\" <> \"ToUserId\"");
        });
    }
}
