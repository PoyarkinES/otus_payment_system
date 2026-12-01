using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Tests.Fakes;

public sealed class InMemoryIdempotencyRepository : IIdempotencyRepository
{
    public List<IdempotencyRecord> Records { get; } = [];
    public Func<Guid, string, IdempotencyRecord?>? OverrideGet { get; set; }

    public Task<IdempotencyRecord?> GetAsync(Guid fromUserId, string key, CancellationToken ct = default) =>
        Task.FromResult(OverrideGet?.Invoke(fromUserId, key)
            ?? Records.SingleOrDefault(record => record.FromUserId == fromUserId && record.Key == key));

    public Task AddAsync(IdempotencyRecord record, CancellationToken ct = default)
    {
        Records.Add(record);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryTransferRepository : ITransferRepository
{
    public List<Transfer> Transfers { get; } = [];

    public Task<Transfer?> GetAsync(Guid transferId, CancellationToken ct = default) =>
        Task.FromResult(Transfers.SingleOrDefault(transfer => transfer.Id == transferId));

    public Task<IReadOnlyCollection<Transfer>> GetByUserAsync(Guid fromUserId, int limit, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyCollection<Transfer>>(Transfers
            .Where(transfer => transfer.FromUserId == fromUserId)
            .OrderByDescending(transfer => transfer.CreatedAt)
            .Take(limit)
            .ToArray());

    public Task AddAsync(Transfer transfer, CancellationToken ct = default)
    {
        Transfers.Add(transfer);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryOutboxRepository : IOutboxRepository
{
    public List<OutboxMessage> Messages { get; } = [];

    public Task AddAsync(OutboxMessage message, CancellationToken ct = default)
    {
        Messages.Add(message);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryTransferAuditRepository : ITransferAuditRepository
{
    public List<TransferAuditEntry> Entries { get; } = [];

    public Task AddAsync(TransferAuditEntry entry, CancellationToken ct = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

public sealed class CountingUnitOfWork : IPaymentsUnitOfWork
{
    public int SaveCount { get; private set; }
    public Func<int, Exception?>? OnSave { get; set; }

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        SaveCount++;
        var exception = OnSave?.Invoke(SaveCount);
        if (exception is not null)
            throw exception;
        return Task.CompletedTask;
    }
}

public sealed class CapturingWorkChannel : ITransferWorkChannel
{
    public List<TransferWorkItem> Items { get; } = [];

    public ValueTask EnqueueAsync(TransferWorkItem item, CancellationToken ct = default)
    {
        Items.Add(item);
        return ValueTask.CompletedTask;
    }
}
