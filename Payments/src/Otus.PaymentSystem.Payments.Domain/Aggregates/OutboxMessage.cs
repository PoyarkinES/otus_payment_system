using System.Text.Json;
using Otus.PaymentSystem.SharedKernel.Events;

namespace Otus.PaymentSystem.Payments.Domain.Aggregates;

public sealed class OutboxMessage
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public Guid Id { get; private set; }
    public string EventType { get; private set; } = null!;
    public string RoutingKey { get; private set; } = null!;
    public string Payload { get; private set; } = null!;
    public DateTimeOffset OccurredAt { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }

    private OutboxMessage()
    {
    }

    private OutboxMessage(IApplicationEvent applicationEvent)
    {
        Id = applicationEvent.EventId;
        EventType = applicationEvent.GetType().Name;
        RoutingKey = applicationEvent.RoutingKey;
        Payload = JsonSerializer.Serialize(applicationEvent, applicationEvent.GetType(), SerializerOptions);
        OccurredAt = applicationEvent.Timestamp;
        NextAttemptAt = OccurredAt;
    }

    public static OutboxMessage Create(IApplicationEvent applicationEvent) => new(applicationEvent);

    public void MarkPublished(DateTimeOffset now)
    {
        PublishedAt = now;
        Attempts++;
    }

    public void MarkAttempt(DateTimeOffset nextAttemptAt)
    {
        Attempts++;
        NextAttemptAt = nextAttemptAt;
    }
}
