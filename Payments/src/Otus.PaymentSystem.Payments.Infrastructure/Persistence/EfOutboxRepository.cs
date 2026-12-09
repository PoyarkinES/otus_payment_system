using Microsoft.EntityFrameworkCore;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence;

public sealed class EfOutboxRepository(PaymentsDbContext db) : IOutboxRepository
{
    public async Task AddAsync(OutboxMessage message, CancellationToken ct = default) =>
        await db.Outbox.AddAsync(message, ct);
}
