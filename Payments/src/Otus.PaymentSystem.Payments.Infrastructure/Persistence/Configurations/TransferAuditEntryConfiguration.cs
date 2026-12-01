using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence.Configurations;

public sealed class TransferAuditEntryConfiguration : IEntityTypeConfiguration<TransferAuditEntry>
{
    public void Configure(EntityTypeBuilder<TransferAuditEntry> builder)
    {
        builder.ToTable("TransferAudit");
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).ValueGeneratedNever();
        builder.Property(entry => entry.TransferId).IsRequired();
        builder.Property(entry => entry.ActorUserId).IsRequired();
        builder.Property(entry => entry.EventType).HasMaxLength(50).IsRequired();
        builder.Property(entry => entry.FromStatus).HasMaxLength(20);
        builder.Property(entry => entry.ToStatus).HasMaxLength(20).IsRequired();
        builder.Property(entry => entry.Amount).HasColumnType("numeric(18,4)").IsRequired();
        builder.Property(entry => entry.Currency).HasMaxLength(3).IsRequired();
        builder.Property(entry => entry.FailureCode).HasMaxLength(100);
        builder.Property(entry => entry.FailureMessage).HasMaxLength(1000);
        builder.Property(entry => entry.CorrelationId).IsRequired();
        builder.Property(entry => entry.OccurredAt).HasColumnType("timestamptz").IsRequired();
        builder.HasIndex(entry => new { entry.TransferId, entry.OccurredAt });
    }
}
