using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface ITransferRepository
{
    Task<Transfer?> GetAsync(Guid transferId, CancellationToken ct = default);
    Task<IReadOnlyCollection<Transfer>> GetByUserAsync(Guid fromUserId, int limit, CancellationToken ct = default);
    Task AddAsync(Transfer transfer, CancellationToken ct = default);
}
