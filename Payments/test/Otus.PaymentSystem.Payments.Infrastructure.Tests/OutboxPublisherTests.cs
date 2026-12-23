using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Messaging.RabbitMq;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.Events;
using Otus.PaymentSystem.Payments.Infrastructure.Messaging;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Otus.PaymentSystem.Payments.Infrastructure.Tests;

public class OutboxPublisherTests
{
    [Fact]
    public async Task ProcessBatchAsync_PublishesOutboxMessageAndReturnsSuccess()
    {
        OutboxMessage message = CreateOutboxMessage();
        var store = new FakeOutboxBatchStore(message);
        var eventPublisher = new FakeIntegrationEventPublisher();
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, eventPublisher);

        OutboxBatchResult result = await publisher.ProcessBatchAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.PublishedCount);
        PublishedMessage publishedMessage = Assert.Single(eventPublisher.Messages);
        Assert.Equal(message.RoutingKey, publishedMessage.RoutingKey);
        Assert.Equal(message.Id, publishedMessage.MessageId);
        Assert.Equal(message.EventType, publishedMessage.EventName);
        Assert.Equal(message.Payload, publishedMessage.Payload);
        Assert.Equal(message.OccurredAt, publishedMessage.OccurredAt);
        Assert.Equal("payment.transfer.created", publishedMessage.RoutingKey);
    }

    [Fact]
    public async Task ProcessBatchAsync_WhenPublishingFails_ReturnsFailure()
    {
        var store = new FakeOutboxBatchStore(CreateOutboxMessage());
        var eventPublisher = new FakeIntegrationEventPublisher(alwaysFail: true);
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, eventPublisher);

        OutboxBatchResult result = await publisher.ProcessBatchAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.PublishedCount);
        Assert.Single(eventPublisher.Messages);
    }

    [Fact]
    public async Task ProcessBatchAsync_WhenRetried_PreservesMessageId()
    {
        OutboxMessage message = CreateOutboxMessage();
        var store = new FakeOutboxBatchStore(message);
        var eventPublisher = new FakeIntegrationEventPublisher(failOnCallNumber: 1);
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, eventPublisher);

        OutboxBatchResult failedAttempt = await publisher.ProcessBatchAsync(CancellationToken.None);
        OutboxBatchResult successfulRetry = await publisher.ProcessBatchAsync(CancellationToken.None);

        Assert.False(failedAttempt.Succeeded);
        Assert.True(successfulRetry.Succeeded);
        Assert.Equal(2, eventPublisher.Messages.Count);
        Assert.All(eventPublisher.Messages, published => Assert.Equal(message.Id, published.MessageId));
    }

    [Fact]
    public async Task ExecuteAsync_WhenPublishingFails_AppliesExponentialBackoff()
    {
        var store = new FakeOutboxBatchStore(CreateOutboxMessage());
        var eventPublisher = new FakeIntegrationEventPublisher(alwaysFail: true);
        var delay = new ControlledDelay();
        await using ServiceProvider provider = CreateServiceProvider(store);
        using var publisher = CreateOutboxPublisher(provider, eventPublisher, delay.DelayAsync);

        await publisher.StartAsync(CancellationToken.None);

        ControlledDelay.DelayRequest firstDelay = await delay.TakeNextAsync();
        Assert.Equal(OutboxPublisher.InitialBackoff, firstDelay.Delay);
        Assert.Equal(1, store.PublishPendingCalls);

        firstDelay.Complete();
        ControlledDelay.DelayRequest secondDelay = await delay.TakeNextAsync();
        Assert.Equal(TimeSpan.FromSeconds(2), secondDelay.Delay);
        Assert.Equal(2, store.PublishPendingCalls);

        secondDelay.Complete();
        ControlledDelay.DelayRequest thirdDelay = await delay.TakeNextAsync();
        Assert.Equal(TimeSpan.FromSeconds(4), thirdDelay.Delay);
        Assert.Equal(3, store.PublishPendingCalls);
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
        Assert.True(publisher.ExecuteTask.IsCompleted);
    }

    private static OutboxMessage CreateOutboxMessage()
    {
        var domainEvent = new TransferCreated(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            150m,
            "RUB",
            DateTimeOffset.UtcNow)
        {
            CorrelationId = Guid.NewGuid()
        };

        return OutboxMessage.Create(domainEvent);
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

    private sealed class FakeOutboxBatchStore(params OutboxMessage[] messages) : IOutboxBatchStore
    {
        private readonly OutboxMessage[] _messages = messages;
        private int _publishPendingCalls;

        public int PublishPendingCalls => Volatile.Read(ref _publishPendingCalls);

        public async Task<int> PublishPendingAsync(
            Func<OutboxMessage, CancellationToken, Task> publishMessageAsync,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _publishPendingCalls);
            foreach (OutboxMessage message in _messages)
            {
                await publishMessageAsync(message, cancellationToken);
            }

            return _messages.Length;
        }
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
