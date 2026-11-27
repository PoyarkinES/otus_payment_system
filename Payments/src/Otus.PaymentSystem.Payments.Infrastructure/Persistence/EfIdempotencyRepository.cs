using Microsoft.EntityFrameworkCore;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence;

public sealed class EfIdempotencyRepository(PaymentsDbContext db) : IIdempotencyRepository
{
    public Task<IdempotencyRecord?> GetAsync(Guid fromUserId, string key, CancellationToken ct = default) =>
        db.IdempotencyKeys.SingleOrDefaultAsync(record => record.FromUserId == fromUserId && record.Key == key, ct);

    public async Task AddAsync(IdempotencyRecord record, CancellationToken ct = default) =>
        await db.IdempotencyKeys.AddAsync(record, ct);
}
