using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface ITransferAuditRepository
{
    Task AddAsync(TransferAuditEntry entry, CancellationToken ct = default);
}
