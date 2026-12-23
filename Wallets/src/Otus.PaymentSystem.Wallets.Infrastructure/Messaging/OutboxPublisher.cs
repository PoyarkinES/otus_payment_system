using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.Messaging.RabbitMq;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Messaging;

public sealed class OutboxPublisher : BackgroundService
{
    internal static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan EmptyBatchDelay = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IIntegrationEventPublisher _eventPublisher;
    private readonly ILogger<OutboxPublisher> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

    public OutboxPublisher(
        IServiceScopeFactory scopeFactory,
        IIntegrationEventPublisher eventPublisher,
        ILogger<OutboxPublisher> logger)
        : this(scopeFactory, eventPublisher, logger, (delay, cancellationToken) => Task.Delay(delay, cancellationToken))
    {
    }

    internal OutboxPublisher(
        IServiceScopeFactory scopeFactory,
        IIntegrationEventPublisher eventPublisher,
        ILogger<OutboxPublisher> logger,
        Func<TimeSpan, CancellationToken, Task> delayAsync)
    {
        _scopeFactory = scopeFactory;
        _eventPublisher = eventPublisher;
        _logger = logger;
        _delayAsync = delayAsync;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan backoff = InitialBackoff;

        while (!stoppingToken.IsCancellationRequested)
        {
            OutboxBatchResult result = await ProcessBatchAsync(stoppingToken);
            if (!result.Succeeded)
            {
                await _delayAsync(backoff, stoppingToken);
                backoff = TimeSpan.FromSeconds(
                    Math.Min(backoff.TotalSeconds * 2, MaximumBackoff.TotalSeconds));
                continue;
            }

            backoff = InitialBackoff;
            if (result.PublishedCount == 0)
            {
                await _delayAsync(EmptyBatchDelay, stoppingToken);
            }
        }
    }

    internal async Task<OutboxBatchResult> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IOutboxBatchStore outboxBatchStore = scope.ServiceProvider.GetRequiredService<IOutboxBatchStore>();
            int publishedCount = await outboxBatchStore.PublishPendingAsync(
                (message, token) => _eventPublisher.PublishAsync(
                    message.EventType,
                    message.Id,
                    message.EventName,
                    message.Payload,
                    message.OccurredAt,
                    token),
                cancellationToken);
            return new OutboxBatchResult(true, publishedCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Failed to publish an outbox batch; pending messages will be retried.");
            return new OutboxBatchResult(false, 0);
        }
    }
}

internal readonly record struct OutboxBatchResult(bool Succeeded, int PublishedCount);
