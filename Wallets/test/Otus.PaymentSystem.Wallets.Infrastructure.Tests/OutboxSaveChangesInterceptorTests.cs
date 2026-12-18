using Microsoft.EntityFrameworkCore;
using Otus.PaymentSystem.SharedKernel.Events;
using Otus.PaymentSystem.Wallets.Application.Exceptions;
using Otus.PaymentSystem.Wallets.Domain.Aggregates;
using Otus.PaymentSystem.Wallets.Domain.Events;
using Otus.PaymentSystem.Wallets.Domain.ValueObjects;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence.OutboxHandling;
using Otus.PaymentSystem.Wallets.Infrastructure.Tests;
using System.Text.Json;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Tests.Postgres;

[Collection("Wallets PostgreSQL")]
public class OutboxSaveChangesInterceptorTests(PostgresFixture fixture)
{
    private WalletsDbContext CreateDbContext()
    {
        DbContextOptions<WalletsDbContext> options = new DbContextOptionsBuilder<WalletsDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .AddInterceptors(new OutboxSaveChangesInterceptor())
            .Options;
        return new WalletsDbContext(options);
    }

    [Fact]
    public async Task SaveChanges_AfterWalletCreation_CreatesOutboxRecordAndClearsDomainEvents()
    {
        var userId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        var wallet = Wallet.Create(userId, Currency.Rub);
        WalletCreated walletCreatedEvent = Assert.IsType<WalletCreated>(
            Assert.Single(wallet.DomainEvents));

        await repo.AddAsync(wallet);
        await repo.SaveChangesAsync();

        Assert.Empty(wallet.DomainEvents);

        Outbox outbox = await db.Outbox
            .AsNoTracking()
            .SingleAsync(record => record.Id == walletCreatedEvent.EventId);

        using var payload = JsonDocument.Parse(outbox.Payload);

        Assert.Equal(walletCreatedEvent.EventId, outbox.Id);
        Assert.Equal(walletCreatedEvent.CorrelationId, outbox.CorrelationId);
        Assert.Equal(nameof(WalletCreated), outbox.EventName);
        Assert.Equal("wallet.created", outbox.EventType);
        Assert.Null(outbox.PublishedAt);
        Assert.InRange(
            (outbox.OccurredAt - walletCreatedEvent.Timestamp).Duration(),
            TimeSpan.Zero,
            TimeSpan.FromMicroseconds(1));
        Assert.True(
            payload.RootElement.TryGetProperty("walletId", out JsonElement walletIdElement) &&
            walletIdElement.GetGuid() == walletCreatedEvent.WalletId);
        Assert.True(
            payload.RootElement.TryGetProperty("userId", out JsonElement userIdElement) &&
            userIdElement.GetGuid() == walletCreatedEvent.UserId);
        Assert.True(
            payload.RootElement.TryGetProperty("currency", out JsonElement currencyElement) &&
            currencyElement.GetString() == walletCreatedEvent.Currency);
        Assert.True(
            payload.RootElement.TryGetProperty("eventId", out JsonElement eventIdElement) &&
            eventIdElement.GetGuid() == walletCreatedEvent.EventId);
        Assert.True(
            payload.RootElement.TryGetProperty("correlationId", out JsonElement correlationIdElement) &&
            correlationIdElement.GetGuid() == walletCreatedEvent.CorrelationId);
        Assert.True(
            payload.RootElement.TryGetProperty("timestamp", out JsonElement timestampElement) &&
            timestampElement.GetDateTimeOffset() == walletCreatedEvent.Timestamp);
    }

    [Fact]
    public async Task SaveChanges_Repeatedly_DoesNotDuplicateOutboxRecord()
    {
        var userId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        var wallet = Wallet.Create(userId, Currency.Rub);
        WalletCreated walletCreatedEvent = Assert.IsType<WalletCreated>(
            Assert.Single(wallet.DomainEvents));

        await repo.AddAsync(wallet);
        await repo.SaveChangesAsync();
        await repo.SaveChangesAsync();

        int outboxRecordCount = await db.Outbox
            .AsNoTracking()
            .CountAsync(record => record.Id == walletCreatedEvent.EventId);

        Assert.Equal(1, outboxRecordCount);
    }

    [Fact]
    public async Task SaveChanges_AfterDeposit_CreatesOutboxRecordAndClearsDomainEvents()
    {
        var userId = Guid.NewGuid();
        var operationId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        var wallet = Wallet.Create(userId, Currency.Rub);
        await repo.AddAsync(wallet);
        await repo.SaveChangesAsync();

        Assert.Empty(wallet.DomainEvents);

        wallet.Deposit(Money.Create(100m, Currency.Rub), operationId);
        BalanceDeposited depositEvent = Assert.IsType<BalanceDeposited>(
            Assert.Single(wallet.DomainEvents));

        await repo.SaveChangesAsync();

        Assert.Empty(wallet.DomainEvents);

        Outbox outbox = await db.Outbox
            .AsNoTracking()
            .SingleAsync(record => record.Id == depositEvent.EventId);

        using var payload = JsonDocument.Parse(outbox.Payload);

        Assert.Equal(depositEvent.EventId, outbox.Id);
        Assert.Equal(depositEvent.CorrelationId, outbox.CorrelationId);
        Assert.Equal(nameof(BalanceDeposited), outbox.EventName);
        Assert.Equal("wallet.balance.deposited", outbox.EventType);
        Assert.Null(outbox.PublishedAt);
        Assert.True(
            payload.RootElement.TryGetProperty("walletId", out JsonElement walletIdElement) &&
            walletIdElement.GetGuid() == depositEvent.WalletId);
        Assert.True(
            payload.RootElement.TryGetProperty("eventId", out JsonElement eventIdElement) &&
            eventIdElement.GetGuid() == depositEvent.EventId);
        Assert.True(
            payload.RootElement.TryGetProperty("amount", out JsonElement amountElement) &&
            amountElement.GetDecimal() == depositEvent.Amount);
        Assert.True(
            payload.RootElement.TryGetProperty("currency", out JsonElement currencyElement) &&
            currencyElement.GetString() == depositEvent.Currency);
        Assert.True(
            payload.RootElement.TryGetProperty("operationId", out JsonElement operationIdElement) &&
            operationIdElement.GetGuid() == depositEvent.OperationId);
        Assert.InRange(
            (outbox.OccurredAt - depositEvent.Timestamp).Duration(),
            TimeSpan.Zero,
            TimeSpan.FromMicroseconds(1));
    }

    [Fact]
    public async Task SaveChanges_AfterWithdraw_CreatesOutboxRecordAndClearsDomainEvents()
    {
        var userId = Guid.NewGuid();
        var operationId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        var wallet = Wallet.Create(userId, Currency.Rub);
        await repo.AddAsync(wallet);
        await repo.SaveChangesAsync();

        wallet.Deposit(Money.Create(100m, Currency.Rub), Guid.NewGuid());
        await repo.SaveChangesAsync();

        wallet.Withdraw(Money.Create(25m, Currency.Rub), operationId);
        BalanceWithdrawn withdrawnEvent = Assert.IsType<BalanceWithdrawn>(
            Assert.Single(wallet.DomainEvents));

        await repo.SaveChangesAsync();

        Assert.Empty(wallet.DomainEvents);

        Outbox outbox = await AssertOutboxRecordAsync(db, withdrawnEvent, "wallet.balance.withdrawn");
        using var payload = JsonDocument.Parse(outbox.Payload);

        Assert.True(
            payload.RootElement.TryGetProperty("walletId", out JsonElement walletIdElement) &&
            walletIdElement.GetGuid() == withdrawnEvent.WalletId);
        Assert.True(
            payload.RootElement.TryGetProperty("amount", out JsonElement amountElement) &&
            amountElement.GetDecimal() == withdrawnEvent.Amount);
        Assert.True(
            payload.RootElement.TryGetProperty("currency", out JsonElement currencyElement) &&
            currencyElement.GetString() == withdrawnEvent.Currency);
        Assert.True(
            payload.RootElement.TryGetProperty("operationId", out JsonElement operationIdElement) &&
            operationIdElement.GetGuid() == withdrawnEvent.OperationId);
    }

    [Fact]
    public async Task SaveChanges_AfterTransferIn_CreatesOutboxRecordAndClearsDomainEvents()
    {
        var userId = Guid.NewGuid();
        var transferId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        var wallet = Wallet.Create(userId, Currency.Rub);
        await repo.AddAsync(wallet);
        await repo.SaveChangesAsync();

        wallet.ReceiveTransfer(transferId, Money.Create(40m, Currency.Rub));
        BalanceTransferredIn transferredInEvent = Assert.IsType<BalanceTransferredIn>(
            Assert.Single(wallet.DomainEvents));

        await repo.SaveChangesAsync();

        Assert.Empty(wallet.DomainEvents);

        Outbox outbox = await AssertOutboxRecordAsync(db, transferredInEvent, "wallet.balance.transferred.in");
        using var payload = JsonDocument.Parse(outbox.Payload);

        Assert.True(
            payload.RootElement.TryGetProperty("walletId", out JsonElement walletIdElement) &&
            walletIdElement.GetGuid() == transferredInEvent.WalletId);
        Assert.True(
            payload.RootElement.TryGetProperty("amount", out JsonElement amountElement) &&
            amountElement.GetDecimal() == transferredInEvent.Amount);
        Assert.True(
            payload.RootElement.TryGetProperty("currency", out JsonElement currencyElement) &&
            currencyElement.GetString() == transferredInEvent.Currency);
        Assert.True(
            payload.RootElement.TryGetProperty("transferId", out JsonElement transferIdElement) &&
            transferIdElement.GetGuid() == transferredInEvent.TransferId);
    }

    [Fact]
    public async Task SaveChanges_AfterTransferOut_CreatesOutboxRecordAndClearsDomainEvents()
    {
        var userId = Guid.NewGuid();
        var recipientUserId = Guid.NewGuid();
        var transferId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        var wallet = Wallet.Create(userId, Currency.Rub);
        await repo.AddAsync(wallet);
        await repo.SaveChangesAsync();

        wallet.Deposit(Money.Create(100m, Currency.Rub), Guid.NewGuid());
        await repo.SaveChangesAsync();

        var hold = wallet.PlaceHold(transferId, Money.Create(30m, Currency.Rub), userId, recipientUserId);
        await repo.SaveChangesAsync();

        Assert.True(wallet.ConfirmHold(hold.Id));
        BalanceTransferredOut transferredOutEvent = Assert.IsType<BalanceTransferredOut>(
            Assert.Single(wallet.DomainEvents));

        await repo.SaveChangesAsync();

        Assert.Empty(wallet.DomainEvents);

        Outbox outbox = await AssertOutboxRecordAsync(db, transferredOutEvent, "wallet.balance.transferred.out");
        using var payload = JsonDocument.Parse(outbox.Payload);

        Assert.True(
            payload.RootElement.TryGetProperty("walletId", out JsonElement walletIdElement) &&
            walletIdElement.GetGuid() == transferredOutEvent.WalletId);
        Assert.True(
            payload.RootElement.TryGetProperty("amount", out JsonElement amountElement) &&
            amountElement.GetDecimal() == transferredOutEvent.Amount);
        Assert.True(
            payload.RootElement.TryGetProperty("currency", out JsonElement currencyElement) &&
            currencyElement.GetString() == transferredOutEvent.Currency);
        Assert.True(
            payload.RootElement.TryGetProperty("transferId", out JsonElement transferIdElement) &&
            transferIdElement.GetGuid() == transferredOutEvent.TransferId);
    }

    [Fact]
    public async Task SaveChanges_AfterHoldWithoutApplicationEvent_DoesNotCreateOutboxRecord()
    {
        var userId = Guid.NewGuid();
        var recipientUserId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        var wallet = Wallet.Create(userId, Currency.Rub);
        await repo.AddAsync(wallet);
        await repo.SaveChangesAsync();

        wallet.Deposit(Money.Create(100m, Currency.Rub), Guid.NewGuid());
        await repo.SaveChangesAsync();

        Guid[] outboxIdsBeforeHold = db.ChangeTracker.Entries<Outbox>()
            .Select(entry => entry.Entity.Id)
            .OrderBy(id => id)
            .ToArray();

        wallet.PlaceHold(Guid.NewGuid(), Money.Create(30m, Currency.Rub), userId, recipientUserId);
        Assert.DoesNotContain(wallet.DomainEvents, domainEvent => domainEvent is IApplicationEvent);

        await repo.SaveChangesAsync();

        Guid[] outboxIdsAfterHold = db.ChangeTracker.Entries<Outbox>()
            .Select(entry => entry.Entity.Id)
            .OrderBy(id => id)
            .ToArray();

        Assert.Equal(outboxIdsBeforeHold, outboxIdsAfterHold);
        Assert.Empty(wallet.DomainEvents);
    }

    [Fact]
    public async Task SaveChanges_WhenWalletInsertFails_KeepsDomainEventsAndDoesNotCreateOutboxRecord()
    {
        var userId = Guid.NewGuid();

        await using WalletsDbContext db = CreateDbContext();
        var repo = new EfWalletRepository(db);

        await repo.AddAsync(Wallet.Create(userId, Currency.Rub));
        await repo.SaveChangesAsync();

        var duplicateWallet = Wallet.Create(userId, Currency.Rub);
        WalletCreated walletCreatedEvent = Assert.IsType<WalletCreated>(
            Assert.Single(duplicateWallet.DomainEvents));

        await repo.AddAsync(duplicateWallet);

        await Assert.ThrowsAsync<DuplicateWalletException>(() => repo.SaveChangesAsync());

        Assert.Same(walletCreatedEvent, Assert.Single(duplicateWallet.DomainEvents));
        Assert.False(await db.Outbox
            .AsNoTracking()
            .AnyAsync(record => record.Id == walletCreatedEvent.EventId));
    }

    private static async Task<Outbox> AssertOutboxRecordAsync(
        WalletsDbContext db,
        IApplicationEvent applicationEvent,
        string expectedRoutingKey)
    {
        Outbox outbox = await db.Outbox
            .AsNoTracking()
            .SingleAsync(record => record.Id == applicationEvent.EventId);

        Assert.Equal(applicationEvent.EventId, outbox.Id);
        Assert.Equal(applicationEvent.CorrelationId, outbox.CorrelationId);
        Assert.Equal(applicationEvent.GetType().Name, outbox.EventName);
        Assert.Equal(expectedRoutingKey, outbox.EventType);
        Assert.Null(outbox.PublishedAt);
        Assert.InRange(
            (outbox.OccurredAt - applicationEvent.Timestamp).Duration(),
            TimeSpan.Zero,
            TimeSpan.FromMicroseconds(1));

        using var payload = JsonDocument.Parse(outbox.Payload);
        Assert.True(
            payload.RootElement.TryGetProperty("eventId", out JsonElement eventIdElement) &&
            eventIdElement.GetGuid() == applicationEvent.EventId);
        Assert.True(
            payload.RootElement.TryGetProperty("correlationId", out JsonElement correlationIdElement) &&
            correlationIdElement.GetGuid() == applicationEvent.CorrelationId);
        Assert.True(
            payload.RootElement.TryGetProperty("contextName", out JsonElement contextNameElement) &&
            contextNameElement.GetString() == "Wallets");
        Assert.True(
            payload.RootElement.TryGetProperty("routingKey", out JsonElement routingKeyElement) &&
            routingKeyElement.GetString() == expectedRoutingKey);
        Assert.True(
            payload.RootElement.TryGetProperty("timestamp", out JsonElement timestampElement) &&
            timestampElement.GetDateTimeOffset() == applicationEvent.Timestamp);

        return outbox;
    }
}