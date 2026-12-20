using Microsoft.EntityFrameworkCore;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence;

public sealed class EfTransferRepository(PaymentsDbContext db) : ITransferRepository
{
    public Task<Transfer?> GetAsync(Guid transferId, CancellationToken ct = default) =>
        db.Transfers.SingleOrDefaultAsync(transfer => transfer.Id == transferId, ct);

    public async Task<IReadOnlyCollection<Transfer>> GetByUserAsync(Guid fromUserId, int limit, CancellationToken ct = default) =>
        await db.Transfers
            .Where(transfer => transfer.FromUserId == fromUserId)
            .OrderByDescending(transfer => transfer.CreatedAt)
            .Take(limit)
            .ToArrayAsync(ct);

    public async Task AddAsync(Transfer transfer, CancellationToken ct = default) =>
        await db.Transfers.AddAsync(transfer, ct);
}
