using Microsoft.EntityFrameworkCore;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence;

namespace Otus.PaymentSystem.Payments.Infrastructure.Tests;

[Collection("Payments PostgreSQL")]
public class PaymentsPersistencePostgresTests(PostgresFixture fixture)
{
    private PaymentsDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options);

    private static async Task SaveNewTransferAsync(PaymentsDbContext db, Transfer transfer, Guid correlationId)
    {
        var unitOfWork = new PaymentsUnitOfWork(db);
        await new EfTransferRepository(db).AddAsync(transfer);
        foreach (var domainEvent in transfer.Events)
            await new EfOutboxRepository(db).AddAsync(OutboxMessage.Create(domainEvent));
        await new EfTransferAuditRepository(db).AddAsync(TransferAuditEntry.Create(transfer, fromStatus: null, correlationId));
        await unitOfWork.SaveChangesAsync();
        transfer.ClearEvents();
    }

    private static async Task SaveTransitionAsync(
        PaymentsDbContext db,
        Transfer transfer,
        TransferStatus fromStatus,
        Guid correlationId)
    {
        foreach (var domainEvent in transfer.Events)
            await new EfOutboxRepository(db).AddAsync(OutboxMessage.Create(domainEvent));
        await new EfTransferAuditRepository(db).AddAsync(TransferAuditEntry.Create(transfer, fromStatus, correlationId));
        await new PaymentsUnitOfWork(db).SaveChangesAsync();
        transfer.ClearEvents();
    }

    [Fact]
    public async Task SaveChanges_PersistsTransferOutboxAuditAndIdempotency()
    {
        var fromUserId = Guid.NewGuid();
        var toUserId = Guid.NewGuid();
        var correlationId = Guid.NewGuid();
        const string idempotencyKey = "atomic-create";

        var transfer = Transfer.Create(fromUserId, toUserId, Money.Create(150m, "RUB"), correlationId);
        var eventId = transfer.Events.Single().EventId;
        var now = DateTimeOffset.UtcNow;
        var record = IdempotencyRecord.Start(fromUserId, idempotencyKey, new string('a', 64), now);
        record.CompleteAccepted(transfer.Id, "{\"transferId\":\"x\",\"status\":\"Created\"}", now);

        await using (var db = CreateDbContext())
        {
            var unitOfWork = new PaymentsUnitOfWork(db);
            await new EfTransferRepository(db).AddAsync(transfer);
            foreach (var domainEvent in transfer.Events)
                await new EfOutboxRepository(db).AddAsync(OutboxMessage.Create(domainEvent));
            await new EfTransferAuditRepository(db).AddAsync(TransferAuditEntry.Create(transfer, fromStatus: null, correlationId));
            await new EfIdempotencyRepository(db).AddAsync(record);
            await unitOfWork.SaveChangesAsync();
            transfer.ClearEvents();
        }

        Assert.Empty(transfer.Events);

        await using (var db = CreateDbContext())
        {
            var stored = await new EfTransferRepository(db).GetAsync(transfer.Id);
            Assert.NotNull(stored);
            Assert.Equal(fromUserId, stored!.FromUserId);
            Assert.Equal(toUserId, stored.ToUserId);
            Assert.Equal(150m, stored.Amount);
            Assert.Equal("RUB", stored.Currency);
            Assert.Equal(TransferStatus.Created, stored.Status);
            Assert.Null(stored.HoldId);
            Assert.Null(stored.SourceWalletId);

            var outbox = await db.Outbox.AsNoTracking().SingleAsync(message => message.Id == eventId);
            Assert.Equal("TransferCreated", outbox.EventType);
            Assert.Equal("payment.transfer.created", outbox.RoutingKey);
            Assert.Contains(transfer.Id.ToString(), outbox.Payload);
            Assert.Contains(toUserId.ToString(), outbox.Payload);
            Assert.Null(outbox.PublishedAt);
            Assert.Equal(0, outbox.Attempts);
            Assert.Equal(outbox.OccurredAt, outbox.NextAttemptAt);

            var audit = await db.TransferAudit.AsNoTracking().SingleAsync(entry => entry.TransferId == transfer.Id);
            Assert.Equal(fromUserId, audit.ActorUserId);
            Assert.Equal("TransferCreated", audit.EventType);
            Assert.Null(audit.FromStatus);
            Assert.Equal("Created", audit.ToStatus);
            Assert.Equal(150m, audit.Amount);
            Assert.Equal("RUB", audit.Currency);
            Assert.Null(audit.FailureCode);
            Assert.Equal(correlationId, audit.CorrelationId);

            var storedRecord = await new EfIdempotencyRepository(db).GetAsync(fromUserId, idempotencyKey);
            Assert.NotNull(storedRecord);
            Assert.Equal(IdempotencyState.Completed, storedRecord!.State);
            Assert.Equal(202, storedRecord.HttpStatus);
            Assert.Equal(transfer.Id, storedRecord.TransferId);
            Assert.Equal("{\"transferId\":\"x\",\"status\":\"Created\"}", storedRecord.ResponseBody);
            Assert.Equal(new string('a', 64), storedRecord.RequestHash);
        }
    }

    [Fact]
    public async Task SaveChanges_WhenIdempotencyConflict_RollsBackTransferOutboxAndAudit()
    {
        var fromUserId = Guid.NewGuid();
        const string idempotencyKey = "atomic-conflict";
        var now = DateTimeOffset.UtcNow;

        await using (var db = CreateDbContext())
        {
            var original = IdempotencyRecord.Start(fromUserId, idempotencyKey, new string('1', 64), now);
            await new EfIdempotencyRepository(db).AddAsync(original);
            await new PaymentsUnitOfWork(db).SaveChangesAsync();
        }

        var transfer = Transfer.Create(fromUserId, Guid.NewGuid(), Money.Create(75m, "RUB"), Guid.NewGuid());
        var eventId = transfer.Events.Single().EventId;
        var duplicate = IdempotencyRecord.Start(fromUserId, idempotencyKey, new string('2', 64), now);

        await using (var db = CreateDbContext())
        {
            var unitOfWork = new PaymentsUnitOfWork(db);
            await new EfTransferRepository(db).AddAsync(transfer);
            foreach (var domainEvent in transfer.Events)
                await new EfOutboxRepository(db).AddAsync(OutboxMessage.Create(domainEvent));
            await new EfTransferAuditRepository(db).AddAsync(TransferAuditEntry.Create(transfer, fromStatus: null, Guid.NewGuid()));
            await new EfIdempotencyRepository(db).AddAsync(duplicate);

            await Assert.ThrowsAsync<IdempotencyConflictException>(() => unitOfWork.SaveChangesAsync());
        }

        await using (var db = CreateDbContext())
        {
            Assert.Null(await new EfTransferRepository(db).GetAsync(transfer.Id));
            Assert.Null(await db.Outbox.AsNoTracking().SingleOrDefaultAsync(message => message.Id == eventId));
            Assert.Empty(await db.TransferAudit.AsNoTracking().Where(entry => entry.TransferId == transfer.Id).ToArrayAsync());

            var stored = await new EfIdempotencyRepository(db).GetAsync(fromUserId, idempotencyKey);
            Assert.NotNull(stored);
            Assert.Equal(new string('1', 64), stored!.RequestHash);
            Assert.Equal(IdempotencyState.InProgress, stored.State);
            Assert.Null(stored.TransferId);
        }
    }

    [Fact]
    public async Task SaveChanges_PersistsFullLifecycleWithAuditAndOutbox()
    {
        var fromUserId = Guid.NewGuid();
        var toUserId = Guid.NewGuid();
        var correlationId = Guid.NewGuid();
        var holdId = Guid.NewGuid();
        var walletId = Guid.NewGuid();

        var transfer = Transfer.Create(fromUserId, toUserId, Money.Create(300m, "RUB"), correlationId);

        await using (var db = CreateDbContext())
            await SaveNewTransferAsync(db, transfer, correlationId);

        await using (var db = CreateDbContext())
        {
            var loaded = (await new EfTransferRepository(db).GetAsync(transfer.Id))!;
            var fromStatus = loaded.Status;
            loaded.MarkHeld(holdId, walletId, correlationId);
            await SaveTransitionAsync(db, loaded, fromStatus, correlationId);
        }

        await using (var db = CreateDbContext())
        {
            var loaded = (await new EfTransferRepository(db).GetAsync(transfer.Id))!;
            var fromStatus = loaded.Status;
            loaded.Complete(correlationId);
            await SaveTransitionAsync(db, loaded, fromStatus, correlationId);
        }

        await using (var db = CreateDbContext())
        {
            var stored = (await new EfTransferRepository(db).GetAsync(transfer.Id))!;
            Assert.Equal(TransferStatus.Completed, stored.Status);
            Assert.Equal(holdId, stored.HoldId);
            Assert.Equal(walletId, stored.SourceWalletId);
            Assert.NotNull(stored.CompletedAt);
            Assert.Equal(2, stored.Version);

            var outbox = await db.Outbox.AsNoTracking()
                .Where(message => message.Payload.Contains(transfer.Id.ToString()))
                .OrderBy(message => message.OccurredAt)
                .ToArrayAsync();
            Assert.Equal(2, outbox.Length);
            Assert.Equal(["TransferCreated", "TransferCompleted"], outbox.Select(message => message.EventType).ToArray());
            Assert.Equal(
                ["payment.transfer.created", "payment.transfer.completed"],
                outbox.Select(message => message.RoutingKey).ToArray());
            Assert.All(outbox, message =>
            {
                Assert.Null(message.PublishedAt);
                Assert.Equal(0, message.Attempts);
            });

            var audit = await db.TransferAudit.AsNoTracking()
                .Where(entry => entry.TransferId == transfer.Id)
                .OrderBy(entry => entry.OccurredAt)
                .ToArrayAsync();
            Assert.Equal(3, audit.Length);
            Assert.Equal(
                [
                    ("TransferCreated", (string?)null, "Created"),
                    ("TransferHeld", "Created", "Held"),
                    ("TransferCompleted", "Held", "Completed")
                ],
                audit.Select(entry => (entry.EventType, entry.FromStatus, entry.ToStatus)).ToArray());
            Assert.All(audit, entry =>
            {
                Assert.Equal(fromUserId, entry.ActorUserId);
                Assert.Equal(300m, entry.Amount);
                Assert.Equal("RUB", entry.Currency);
                Assert.Equal(correlationId, entry.CorrelationId);
                Assert.Null(entry.FailureCode);
            });
        }
    }

    [Fact]
    public async Task SaveChanges_StaleTransferUpdate_ThrowsTransferConcurrencyException()
    {
        var correlationId = Guid.NewGuid();
        var transfer = Transfer.Create(Guid.NewGuid(), Guid.NewGuid(), Money.Create(50m, "RUB"), correlationId);

        await using (var db = CreateDbContext())
            await SaveNewTransferAsync(db, transfer, correlationId);

        await using var dbA = CreateDbContext();
        await using var dbB = CreateDbContext();
        var transferA = (await new EfTransferRepository(dbA).GetAsync(transfer.Id))!;
        var transferB = (await new EfTransferRepository(dbB).GetAsync(transfer.Id))!;

        var holdA = Guid.NewGuid();
        var correlationA = Guid.NewGuid();
        var fromStatusA = transferA.Status;
        transferA.MarkHeld(holdA, Guid.NewGuid(), correlationA);
        await SaveTransitionAsync(dbA, transferA, fromStatusA, correlationA);

        var correlationB = Guid.NewGuid();
        var fromStatusB = transferB.Status;
        transferB.MarkHeld(Guid.NewGuid(), Guid.NewGuid(), correlationB);
        foreach (var domainEvent in transferB.Events)
            await new EfOutboxRepository(dbB).AddAsync(OutboxMessage.Create(domainEvent));
        await new EfTransferAuditRepository(dbB).AddAsync(TransferAuditEntry.Create(transferB, fromStatusB, correlationB));
        var unitOfWorkB = new PaymentsUnitOfWork(dbB);

        await Assert.ThrowsAsync<TransferConcurrencyException>(() => unitOfWorkB.SaveChangesAsync());

        await using var verify = CreateDbContext();
        var stored = (await new EfTransferRepository(verify).GetAsync(transfer.Id))!;
        Assert.Equal(TransferStatus.Held, stored.Status);
        Assert.Equal(holdA, stored.HoldId);
        Assert.Equal(1, stored.Version);

        var audit = await verify.TransferAudit.AsNoTracking()
            .Where(entry => entry.TransferId == transfer.Id && entry.EventType == "TransferHeld")
            .ToArrayAsync();
        var heldAudit = Assert.Single(audit);
        Assert.Equal(correlationA, heldAudit.CorrelationId);
    }

    [Fact]
    public async Task IdempotencyKeys_AreScopedByUser_AndDuplicateKeyMapsToIdempotencyConflictException()
    {
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        const string key = "scope-key";

        await using (var db = CreateDbContext())
        {
            await new EfIdempotencyRepository(db).AddAsync(
                IdempotencyRecord.Start(userA, key, new string('a', 64), now));
            await new PaymentsUnitOfWork(db).SaveChangesAsync();
        }

        await using (var db = CreateDbContext())
        {
            await new EfIdempotencyRepository(db).AddAsync(
                IdempotencyRecord.Start(userA, key, new string('b', 64), now));
            var unitOfWork = new PaymentsUnitOfWork(db);
            await Assert.ThrowsAsync<IdempotencyConflictException>(() => unitOfWork.SaveChangesAsync());
        }

        await using (var db = CreateDbContext())
        {
            await new EfIdempotencyRepository(db).AddAsync(
                IdempotencyRecord.Start(userB, key, new string('c', 64), now));
            await new PaymentsUnitOfWork(db).SaveChangesAsync();
        }

        await using (var verify = CreateDbContext())
        {
            var repo = new EfIdempotencyRepository(verify);
            Assert.Equal(new string('a', 64), (await repo.GetAsync(userA, key))!.RequestHash);
            Assert.Equal(new string('c', 64), (await repo.GetAsync(userB, key))!.RequestHash);
            Assert.Null(await repo.GetAsync(userA, "other-key"));
            Assert.Equal(2, await verify.IdempotencyKeys.AsNoTracking().CountAsync(r => r.Key == key));
        }
    }

    [Fact]
    public async Task GetByUserAsync_ReturnsOnlyOwnTransfers_NewestFirst_WithLimit()
    {
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var first = Transfer.Create(userA, Guid.NewGuid(), Money.Create(10m, "RUB"), Guid.NewGuid());
        await using (var db = CreateDbContext())
            await SaveNewTransferAsync(db, first, Guid.NewGuid());

        await Task.Delay(20);
        var second = Transfer.Create(userA, Guid.NewGuid(), Money.Create(20m, "RUB"), Guid.NewGuid());
        await using (var db = CreateDbContext())
            await SaveNewTransferAsync(db, second, Guid.NewGuid());

        await Task.Delay(20);
        var third = Transfer.Create(userA, Guid.NewGuid(), Money.Create(30m, "RUB"), Guid.NewGuid());
        var foreign = Transfer.Create(userB, Guid.NewGuid(), Money.Create(40m, "RUB"), Guid.NewGuid());
        await using (var db = CreateDbContext())
        {
            await SaveNewTransferAsync(db, third, Guid.NewGuid());
            await SaveNewTransferAsync(db, foreign, Guid.NewGuid());
        }

        await using (var db = CreateDbContext())
        {
            var repo = new EfTransferRepository(db);

            var limited = await repo.GetByUserAsync(userA, 2);
            Assert.Equal([third.Id, second.Id], limited.Select(transfer => transfer.Id).ToArray());

            var all = await repo.GetByUserAsync(userA, 10);
            Assert.Equal([third.Id, second.Id, first.Id], all.Select(transfer => transfer.Id).ToArray());

            var foreignList = await repo.GetByUserAsync(userB, 10);
            Assert.Equal([foreign.Id], foreignList.Select(transfer => transfer.Id).ToArray());

            Assert.Empty(await repo.GetByUserAsync(Guid.NewGuid(), 10));
        }
    }
}
