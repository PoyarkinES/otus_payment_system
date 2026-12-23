using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Messaging.RabbitMq;
using Otus.PaymentSystem.Wallets.Domain.Aggregates;
using Otus.PaymentSystem.Wallets.Domain.Events;
using Otus.PaymentSystem.Wallets.Domain.ValueObjects;
using Otus.PaymentSystem.Wallets.Infrastructure.Messaging;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Tests;

public class OutboxPublisherTests
{
    [Fact]
    public async Task ProcessBatchAsync_PublishesOutboxMessageWithoutDatabase()
    {
        Outbox message = CreateOutboxMessage();
        var store = new FakeOutboxBatchStore(message);
        var eventPublisher = new FakeIntegrationEventPublisher();
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, eventPublisher);

        OutboxBatchResult result = await publisher.ProcessBatchAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.PublishedCount);
        PublishedMessage publishedMessage = Assert.Single(eventPublisher.Messages);
        Assert.Equal(message.EventType, publishedMessage.RoutingKey);
        Assert.Equal(message.Id, publishedMessage.MessageId);
        Assert.Equal(message.EventName, publishedMessage.EventName);
        Assert.Equal(message.Payload, publishedMessage.Payload);
        Assert.Equal(message.OccurredAt, publishedMessage.OccurredAt);
    }

    [Fact]
    public async Task ProcessBatchAsync_WhenPublishingFails_ReturnsUnsuccessfulResult()
    {
        var store = new FakeOutboxBatchStore(CreateOutboxMessage());
        var eventPublisher = new FakeIntegrationEventPublisher(failPublishing: true);
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, eventPublisher);

        OutboxBatchResult result = await publisher.ProcessBatchAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.PublishedCount);
        Assert.Single(eventPublisher.Messages);
    }

    [Fact]
    public async Task ExecuteAsync_WhenPublishingFails_WaitsBeforeRetryAndKeepsServiceRunning()
    {
        var store = new FakeOutboxBatchStore(CreateOutboxMessage());
        var eventPublisher = new FakeIntegrationEventPublisher(failPublishing: true);
        var delay = new ControlledDelay();
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, eventPublisher, delay.DelayAsync);

        await publisher.StartAsync(CancellationToken.None);
        ControlledDelay.DelayRequest firstDelay = await delay.TakeNextAsync();
        Assert.Equal(OutboxPublisher.InitialBackoff, firstDelay.Delay);
        Assert.Equal(1, store.PublishPendingCalls);

        firstDelay.Complete();
        ControlledDelay.DelayRequest secondDelay = await delay.TakeNextAsync();
        Assert.Equal(2, store.PublishPendingCalls);
        Assert.Equal(TimeSpan.FromTicks(firstDelay.Delay.Ticks * 2), secondDelay.Delay);
        Assert.True(secondDelay.Delay > firstDelay.Delay);

        secondDelay.Complete();
        ControlledDelay.DelayRequest thirdDelay = await delay.TakeNextAsync();
        Assert.Equal(3, store.PublishPendingCalls);
        Assert.Equal(TimeSpan.FromTicks(secondDelay.Delay.Ticks * 2), thirdDelay.Delay);
        Assert.True(thirdDelay.Delay > secondDelay.Delay);
        Assert.NotNull(publisher.ExecuteTask);
        Assert.False(publisher.ExecuteTask!.IsFaulted);

        await publisher.StopAsync(CancellationToken.None);

        Assert.True(publisher.ExecuteTask.IsCompleted);
    }

    [Fact]
    public async Task ExecuteAsync_WhenBatchIsEmpty_WaitsBeforeCheckingAgain()
    {
        var store = new FakeOutboxBatchStore();
        var delay = new ControlledDelay();
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, new FakeIntegrationEventPublisher(), delay.DelayAsync);

        await publisher.StartAsync(CancellationToken.None);
        ControlledDelay.DelayRequest firstDelay = await delay.TakeNextAsync();
        Assert.Equal(OutboxPublisher.EmptyBatchDelay, firstDelay.Delay);
        Assert.Equal(1, store.PublishPendingCalls);

        firstDelay.Complete();
        ControlledDelay.DelayRequest secondDelay = await delay.TakeNextAsync();
        Assert.Equal(OutboxPublisher.EmptyBatchDelay, secondDelay.Delay);
        Assert.Equal(2, store.PublishPendingCalls);

        await publisher.StopAsync(CancellationToken.None);

        Assert.NotNull(publisher.ExecuteTask);
        Assert.True(publisher.ExecuteTask!.IsCompleted);
    }

    private static Outbox CreateOutboxMessage()
    {
        Wallet wallet = Wallet.Create(Guid.NewGuid(), Currency.Rub);
        WalletCreated walletCreated = Assert.IsType<WalletCreated>(Assert.Single(wallet.DomainEvents));
        return Outbox.Create(walletCreated, "{\"walletId\":\"test\"}");
    }

    private static ServiceProvider CreateServiceProvider(IOutboxBatchStore store)
    {
        var services = new ServiceCollection();
        services.AddSingleton(store);
        return services.BuildServiceProvider();
    }

    private static OutboxPublisher CreateOutboxPublisher(
        IServiceProvider serviceProvider,
        IIntegrationEventPublisher eventPublisher,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null) =>
        new(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            eventPublisher,
            NullLogger<OutboxPublisher>.Instance,
            delayAsync ?? ((delay, cancellationToken) => Task.Delay(delay, cancellationToken)));

    private sealed class FakeOutboxBatchStore(params Outbox[] messages) : IOutboxBatchStore
    {
        private readonly Outbox[] _messages = messages;
        private int _publishPendingCalls;

        public int PublishPendingCalls => Volatile.Read(ref _publishPendingCalls);

        public async Task<int> PublishPendingAsync(
            Func<Outbox, CancellationToken, Task> publishMessageAsync,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _publishPendingCalls);
            foreach (Outbox message in _messages)
            {
                await publishMessageAsync(message, cancellationToken);
            }

            return _messages.Length;
        }
    }

    private sealed class FakeIntegrationEventPublisher(bool failPublishing = false) : IIntegrationEventPublisher
    {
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
            return failPublishing
                ? Task.FromException(new InvalidOperationException("Simulated broker failure."))
                : Task.CompletedTask;
        }
    }

    private sealed class ControlledDelay
    {
        private readonly Channel<DelayRequest> _requests = Channel.CreateUnbounded<DelayRequest>();

        public async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            var request = new DelayRequest(delay);
            await _requests.Writer.WriteAsync(request, cancellationToken);
            await request.WaitAsync(cancellationToken);
        }

        public Task<DelayRequest> TakeNextAsync() =>
            _requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public sealed class DelayRequest(TimeSpan delay)
        {
            private readonly TaskCompletionSource _completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public TimeSpan Delay { get; } = delay;

            public void Complete() => _completion.TrySetResult();

            public Task WaitAsync(CancellationToken cancellationToken) =>
                _completion.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed record PublishedMessage(
        string RoutingKey,
        Guid MessageId,
        string EventName,
        string Payload,
        DateTimeOffset OccurredAt);
}
