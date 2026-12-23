using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Messaging.RabbitMq;
using Otus.PaymentSystem.Wallets.Domain.Aggregates;
using Otus.PaymentSystem.Wallets.Domain.Events;
using Otus.PaymentSystem.Wallets.Domain.ValueObjects;
using Otus.PaymentSystem.Wallets.Infrastructure.Messaging;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence.OutboxHandling;
using System.Collections.Concurrent;
using System.Data.Common;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Tests;

[Collection("Wallets PostgreSQL")]
public class OutboxPublisherPostgresTests(PostgresFixture fixture)
{
    [Fact]
    public async Task ProcessBatchAsync_PublishesBatchAndMarksMessagesAsPublished()
    {
        await MarkAllOutboxRecordsAsPublishedAsync();
        Guid eventId = await InsertPendingOutboxRecordAsync();
        Outbox expectedMessage;
        await using (WalletsDbContext db = CreateDbContext())
        {
            expectedMessage = await db.Outbox.AsNoTracking().SingleAsync(message => message.Id == eventId);
        }

        var fakePublisher = new FakeIntegrationEventPublisher();
        var logger = new CapturingLogger<OutboxPublisher>();
        await using ServiceProvider provider = CreatePublisherServiceProvider(fakePublisher);
        var outboxPublisher = CreateOutboxPublisher(provider, fakePublisher, logger);

        OutboxBatchResult result = await outboxPublisher.ProcessBatchAsync(CancellationToken.None);

        Assert.True(result.Succeeded, logger.Exception?.ToString());
        Assert.Equal(1, result.PublishedCount);
        PublishedMessage publishedMessage = Assert.Single(fakePublisher.Messages);
        Assert.Equal(expectedMessage.EventType, publishedMessage.RoutingKey);
        Assert.Equal(expectedMessage.Id, publishedMessage.MessageId);
        Assert.Equal(expectedMessage.EventName, publishedMessage.EventName);
        Assert.Equal(expectedMessage.Payload, publishedMessage.Payload);
        Assert.Equal(expectedMessage.OccurredAt, publishedMessage.OccurredAt);

        await using WalletsDbContext verificationDb = CreateDbContext();
        Outbox savedMessage = await verificationDb.Outbox.AsNoTracking().SingleAsync(message => message.Id == eventId);
        Assert.NotNull(savedMessage.PublishedAt);
    }

    [Fact]
    public async Task ProcessBatchAsync_WhenPublishFails_RollsBackAndKeepsServiceRunning()
    {
        await MarkAllOutboxRecordsAsPublishedAsync();
        await InsertPendingOutboxRecordAsync();
        await InsertPendingOutboxRecordAsync();

        var fakePublisher = new FakeIntegrationEventPublisher(failOnCallNumber: 2);
        await using ServiceProvider provider = CreatePublisherServiceProvider(fakePublisher);
        var outboxPublisher = CreateOutboxPublisher(provider, fakePublisher);

        await outboxPublisher.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => fakePublisher.Messages.Count >= 2, TimeSpan.FromSeconds(5));

        Assert.NotNull(outboxPublisher.ExecuteTask);
        Assert.False(outboxPublisher.ExecuteTask!.IsFaulted);
        await outboxPublisher.StopAsync(CancellationToken.None);

        await using WalletsDbContext verificationDb = CreateDbContext();
        Assert.Equal(2, await verificationDb.Outbox.CountAsync(message => message.PublishedAt == null));
    }

    [Fact]
    public async Task ProcessBatchAsync_WhenBatchIsEmpty_ExecutesOneSelect()
    {
        await MarkAllOutboxRecordsAsPublishedAsync();
        var commandInterceptor = new SelectCountingInterceptor();
        var fakePublisher = new FakeIntegrationEventPublisher();
        await using ServiceProvider provider = CreatePublisherServiceProvider(fakePublisher, commandInterceptor);
        var outboxPublisher = CreateOutboxPublisher(provider, fakePublisher);

        OutboxBatchResult result = await outboxPublisher.ProcessBatchAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.PublishedCount);
        Assert.Equal(1, commandInterceptor.SelectCount);
        Assert.Empty(fakePublisher.Messages);
    }

    [Fact]
    public async Task ProcessBatchAsync_WhenRetried_PreservesMessageId()
    {
        await MarkAllOutboxRecordsAsPublishedAsync();
        Guid eventId = await InsertPendingOutboxRecordAsync();
        var fakePublisher = new FakeIntegrationEventPublisher(failOnCallNumber: 1);
        await using ServiceProvider provider = CreatePublisherServiceProvider(fakePublisher);
        var outboxPublisher = CreateOutboxPublisher(provider, fakePublisher);

        OutboxBatchResult failedAttempt = await outboxPublisher.ProcessBatchAsync(CancellationToken.None);
        OutboxBatchResult successfulRetry = await outboxPublisher.ProcessBatchAsync(CancellationToken.None);

        Assert.False(failedAttempt.Succeeded);
        Assert.True(successfulRetry.Succeeded);
        Assert.Equal(2, fakePublisher.Messages.Count);
        Assert.All(fakePublisher.Messages, message => Assert.Equal(eventId, message.MessageId));
    }

    private WalletsDbContext CreateDbContext()
    {
        DbContextOptions<WalletsDbContext> options = new DbContextOptionsBuilder<WalletsDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .Options;
        return new WalletsDbContext(options);
    }

    private async Task MarkAllOutboxRecordsAsPublishedAsync()
    {
        await using WalletsDbContext db = CreateDbContext();
        await db.Outbox.ExecuteUpdateAsync(
            update => update.SetProperty(message => message.PublishedAt, DateTimeOffset.UtcNow));
    }

    private async Task<Guid> InsertPendingOutboxRecordAsync()
    {
        DbContextOptions<WalletsDbContext> options = new DbContextOptionsBuilder<WalletsDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .AddInterceptors(new OutboxSaveChangesInterceptor())
            .Options;
        await using var db = new WalletsDbContext(options);
        Wallet wallet = Wallet.Create(Guid.NewGuid(), Currency.Rub);
        Guid eventId = Assert.IsType<WalletCreated>(Assert.Single(wallet.DomainEvents)).EventId;
        db.Wallets.Add(wallet);
        await db.SaveChangesAsync();
        return eventId;
    }

    private ServiceProvider CreatePublisherServiceProvider(
        IIntegrationEventPublisher publisher,
        DbCommandInterceptor? commandInterceptor = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(publisher);
        services.AddScoped<IOutboxBatchStore, EfOutboxBatchStore>();
        services.AddDbContext<WalletsDbContext>(options =>
        {
            options.UseNpgsql(fixture.ConnectionString);
            if (commandInterceptor is not null)
            {
                options.AddInterceptors(commandInterceptor);
            }
        });
        return services.BuildServiceProvider();
    }

    private static OutboxPublisher CreateOutboxPublisher(
        IServiceProvider serviceProvider,
        IIntegrationEventPublisher eventPublisher,
        ILogger<OutboxPublisher>? logger = null) =>
        new(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            eventPublisher,
            logger ?? NullLogger<OutboxPublisher>.Instance);

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (!condition() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }

        Assert.True(condition(), "The outbox publisher did not attempt to publish before the timeout.");
    }

    private sealed class FakeIntegrationEventPublisher(
        int? failOnCallNumber = null,
        bool alwaysFail = false) : IIntegrationEventPublisher
    {
        private int _callCount;
        public ConcurrentQueue<PublishedMessage> Messages { get; } = new();

        public Task PublishAsync(
            string routingKey,
            Guid messageId,
            string eventName,
            string payload,
            DateTimeOffset occurredAt,
            CancellationToken cancellationToken)
        {
            Messages.Enqueue(new PublishedMessage(routingKey, messageId, eventName, payload, occurredAt));
            int callNumber = Interlocked.Increment(ref _callCount);
            if (alwaysFail || callNumber == failOnCallNumber)
            {
                return Task.FromException(new InvalidOperationException("Simulated broker failure."));
            }

            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public Exception? Exception { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Exception = exception;
    }

    private sealed record PublishedMessage(
        string RoutingKey,
        Guid MessageId,
        string EventName,
        string Payload,
        DateTimeOffset OccurredAt);

    private sealed class SelectCountingInterceptor : DbCommandInterceptor
    {
        public int SelectCount { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                SelectCount++;
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
