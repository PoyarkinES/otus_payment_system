using Otus.PaymentSystem.Payments.Domain.Aggregates;
using System;
using System.Collections.Generic;
using System.Text;

namespace Otus.PaymentSystem.Payments.Infrastructure.Messaging
{
    public interface IOutboxBatchStore
    {
        Task<int> PublishPendingAsync(
            Func<OutboxMessage, CancellationToken, Task> publishMessageAsync,
            CancellationToken cancellationToken);
    }
}
