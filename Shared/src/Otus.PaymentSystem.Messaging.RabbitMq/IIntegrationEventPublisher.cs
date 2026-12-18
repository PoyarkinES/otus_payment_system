namespace Otus.PaymentSystem.Messaging.RabbitMq;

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
