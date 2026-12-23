using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.Events;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence.OutboxHandling;

namespace Otus.PaymentSystem.Payments.Infrastructure.Tests;

[Collection("Payments PostgreSQL")]
public class EfOutboxBatchStorePostgresTests(PostgresFixture fixture)
{
    [Fact]
    public async Task PublishPendingAsync_WhenPublishSucceeds_MarksMessagePublishedAndIncrementsAttempts()
    {
        OutboxMessage message = await InsertPendingMessageAsync();
        await using PaymentsDbContext db = CreateDbContext();
        var store = new EfOutboxBatchStore(db, NullLogger<EfOutboxBatchStore>.Instance);

        int publishedCount = await store.PublishPendingAsync(
            (_, _) => Task.CompletedTask,
            CancellationToken.None);

        Assert.Equal(1, publishedCount);

        await using PaymentsDbContext verificationDb = CreateDbContext();
        OutboxMessage saved = await verificationDb.Outbox.SingleAsync(item => item.Id == message.Id);
        Assert.NotNull(saved.PublishedAt);
        Assert.Equal(1, saved.Attempts);
    }

    [Fact]
    public async Task PublishPendingAsync_WhenPublishFails_KeepsMessagePendingAndSchedulesRetry()
    {
        OutboxMessage message = await InsertPendingMessageAsync();
        DateTimeOffset before = DateTimeOffset.UtcNow;
        await using PaymentsDbContext db = CreateDbContext();
        var store = new EfOutboxBatchStore(db, NullLogger<EfOutboxBatchStore>.Instance);

        int publishedCount = await store.PublishPendingAsync(
            (_, _) => Task.FromException(new InvalidOperationException("Broker unavailable")),
            CancellationToken.None);

        Assert.Equal(0, publishedCount);

        await using PaymentsDbContext verificationDb = CreateDbContext();
        OutboxMessage saved = await verificationDb.Outbox.SingleAsync(item => item.Id == message.Id);
        Assert.Null(saved.PublishedAt);
        Assert.Equal(1, saved.Attempts);
        Assert.InRange(saved.NextAttemptAt, before.AddSeconds(1), before.AddSeconds(2));
    }

    [Fact]
    public async Task PublishPendingAsync_WhenBatchHasSuccessAndFailure_ReturnsOnlySuccessCount()
    {
        OutboxMessage success = await InsertPendingMessageAsync();
        OutboxMessage failure = await InsertPendingMessageAsync();
        await using PaymentsDbContext db = CreateDbContext();
        var store = new EfOutboxBatchStore(db, NullLogger<EfOutboxBatchStore>.Instance);

        int publishedCount = await store.PublishPendingAsync(
            (message, _) => message.Id == success.Id
                ? Task.CompletedTask
                : Task.FromException(new InvalidOperationException("Broker unavailable")),
            CancellationToken.None);

        Assert.Equal(1, publishedCount);

        await using PaymentsDbContext verificationDb = CreateDbContext();
        OutboxMessage savedSuccess = await verificationDb.Outbox.SingleAsync(item => item.Id == success.Id);
        OutboxMessage savedFailure = await verificationDb.Outbox.SingleAsync(item => item.Id == failure.Id);
        Assert.NotNull(savedSuccess.PublishedAt);
        Assert.Equal(1, savedSuccess.Attempts);
        Assert.Null(savedFailure.PublishedAt);
        Assert.Equal(1, savedFailure.Attempts);
    }

    [Fact]
    public async Task PublishPendingAsync_WhenNextAttemptIsInFuture_SkipsMessage()
    {
        OutboxMessage message = await InsertPendingMessageAsync();
        await using (PaymentsDbContext setupDb = CreateDbContext())
        {
            OutboxMessage stored = await setupDb.Outbox.SingleAsync(item => item.Id == message.Id);
            stored.MarkAttempt(DateTimeOffset.UtcNow.AddHours(1));
            await setupDb.SaveChangesAsync();
        }

        await using PaymentsDbContext db = CreateDbContext();
        var store = new EfOutboxBatchStore(db, NullLogger<EfOutboxBatchStore>.Instance);

        int publishedCount = await store.PublishPendingAsync(
            (_, _) => Task.CompletedTask,
            CancellationToken.None);

        Assert.Equal(0, publishedCount);

        await using PaymentsDbContext verificationDb = CreateDbContext();
        OutboxMessage saved = await verificationDb.Outbox.SingleAsync(item => item.Id == message.Id);
        Assert.Null(saved.PublishedAt);
        Assert.Equal(1, saved.Attempts);
    }

    [Fact]
    public async Task PublishPendingAsync_WhenCancellationIsRequested_DoesNotSaveMessageChanges()
    {
        OutboxMessage message = await InsertPendingMessageAsync();
        using var cancellation = new CancellationTokenSource();
        await using PaymentsDbContext db = CreateDbContext();
        var store = new EfOutboxBatchStore(db, NullLogger<EfOutboxBatchStore>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.PublishPendingAsync(
                (_, _) =>
                {
                    cancellation.Cancel();
                    return Task.FromCanceled(cancellation.Token);
                },
                cancellation.Token));

        await using PaymentsDbContext verificationDb = CreateDbContext();
        OutboxMessage saved = await verificationDb.Outbox.SingleAsync(item => item.Id == message.Id);
        Assert.Null(saved.PublishedAt);
        Assert.Equal(0, saved.Attempts);
    }

    private PaymentsDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options);

    private async Task<OutboxMessage> InsertPendingMessageAsync()
    {
        var transfer = Transfer.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Money.Create(150m, "RUB"),
            Guid.NewGuid());

        TransferCreated domainEvent = Assert.IsType<TransferCreated>(Assert.Single(transfer.Events));
        OutboxMessage message = OutboxMessage.Create(domainEvent);

        await using PaymentsDbContext db = CreateDbContext();
        await db.Outbox.AddAsync(message);
        await db.SaveChangesAsync();

        return message;
    }
}
