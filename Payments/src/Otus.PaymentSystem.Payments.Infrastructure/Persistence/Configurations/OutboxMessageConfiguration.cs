using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence.Configurations;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("Outbox");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.EventType).HasMaxLength(100).IsRequired();
        builder.Property(message => message.RoutingKey).HasMaxLength(200).IsRequired();
        builder.Property(message => message.Payload).HasColumnType("text").IsRequired();
        builder.Property(message => message.OccurredAt).HasColumnType("timestamptz").IsRequired();
        builder.Property(message => message.PublishedAt).HasColumnType("timestamptz");
        builder.Property(message => message.Attempts).IsRequired();
        builder.Property(message => message.NextAttemptAt).HasColumnType("timestamptz").IsRequired();
        builder.HasIndex(message => new { message.PublishedAt, message.NextAttemptAt });
    }
}
