using Otus.PaymentSystem.Payments.Application.Contracts;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface ITransferWorkChannel
{
    ValueTask EnqueueAsync(TransferWorkItem item, CancellationToken ct = default);
}
