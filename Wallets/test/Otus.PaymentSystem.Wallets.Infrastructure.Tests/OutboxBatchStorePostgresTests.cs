using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.SharedKernel.Events;
using Otus.PaymentSystem.Wallets.Domain.Aggregates;
using Otus.PaymentSystem.Wallets.Domain.ValueObjects;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence.OutboxHandling;
using Otus.PaymentSystem.Wallets.Infrastructure.Tests;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Tests.Postgres;

[Collection("Wallets PostgreSQL")]
public class OutboxBatchStorePostgresTests(PostgresFixture fixture)
{
    [Fact]
    public async Task PublishPendingAsync_WhenPublishingFails_LeavesOutboxRecordUnpublished()
    {
        var options = new DbContextOptionsBuilder<WalletsDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options;
        await using var db = new WalletsDbContext(options);

        Wallet wallet = Wallet.Create(Guid.NewGuid(), Currency.Rub);
        IApplicationEvent applicationEvent = Assert.IsAssignableFrom<IApplicationEvent>(
            Assert.Single(wallet.DomainEvents));
        Outbox message = Outbox.Create(applicationEvent, "{}");
        db.Outbox.Add(message);
        await db.SaveChangesAsync();

        var store = new EfOutboxBatchStore(db, NullLogger<EfOutboxBatchStore>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PublishPendingAsync(
            (_, _) => Task.FromException(new InvalidOperationException("Simulated broker failure.")),
            CancellationToken.None));

        db.ChangeTracker.Clear();
        Outbox persistedMessage = await db.Outbox
            .AsNoTracking()
            .SingleAsync(outbox => outbox.Id == message.Id);

        Assert.Null(persistedMessage.PublishedAt);
    }
}