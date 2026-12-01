using Microsoft.EntityFrameworkCore;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence;

public sealed class EfTransferAuditRepository(PaymentsDbContext db) : ITransferAuditRepository
{
    public async Task AddAsync(TransferAuditEntry entry, CancellationToken ct = default) =>
        await db.TransferAudit.AddAsync(entry, ct);
}
