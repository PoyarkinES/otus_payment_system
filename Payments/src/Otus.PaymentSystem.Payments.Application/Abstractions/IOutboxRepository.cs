using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface IOutboxRepository
{
    Task AddAsync(OutboxMessage message, CancellationToken ct = default);
}
