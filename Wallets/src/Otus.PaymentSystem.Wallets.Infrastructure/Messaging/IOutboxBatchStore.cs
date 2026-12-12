using Otus.PaymentSystem.Wallets.Domain.Aggregates;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Messaging;

public interface IOutboxBatchStore
{
    Task<int> PublishPendingAsync(
        Func<Outbox, CancellationToken, Task> publishMessageAsync,
        CancellationToken cancellationToken);
}