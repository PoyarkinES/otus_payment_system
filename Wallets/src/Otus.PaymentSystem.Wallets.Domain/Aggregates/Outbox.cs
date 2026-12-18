using Otus.PaymentSystem.SharedKernel.Events;
using System;
using System.Collections.Generic;
using System.Text;

namespace Otus.PaymentSystem.Wallets.Domain.Aggregates
{
    public class Outbox
    {
        public Guid Id { get; private set; }
        public Guid CorrelationId { get; private set; }
        public string EventName { get; private set; } = null!;
        public string EventType { get; private set; } = null!;
        public string Payload { get; private set; } = null!;
        public DateTimeOffset OccurredAt { get; private set; }
        public DateTimeOffset? PublishedAt { get; private set; }

        /// <summary>
        /// Инициализирует новый экземпляр класса <see cref="Outbox"/>.
        /// </summary>
        /// <remarks>
        /// Этот конструктор является приватным и, вероятно, используется для десериализации или ORM.
        /// </remarks>
        private Outbox() { }

        public static Outbox Create(IApplicationEvent @event, string payload)
        {
            return new Outbox {
                Id = @event.EventId,
                CorrelationId = @event.CorrelationId,
                EventName = @event.GetType().Name,
                EventType = @event.RoutingKey,
                Payload = payload,
                OccurredAt = @event.Timestamp
            };
        }
    }
}
