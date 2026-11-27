using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface IIdempotencyRepository
{
    Task<IdempotencyRecord?> GetAsync(Guid fromUserId, string key, CancellationToken ct = default);
    Task AddAsync(IdempotencyRecord record, CancellationToken ct = default);
}
