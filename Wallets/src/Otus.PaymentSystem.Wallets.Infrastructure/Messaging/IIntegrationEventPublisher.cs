namespace Otus.PaymentSystem.Wallets.Infrastructure.Messaging;

public interface IIntegrationEventPublisher
{
    Task PublishAsync(
        string routingKey,
        Guid messageId,
        string eventName,
        string payload,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);
}