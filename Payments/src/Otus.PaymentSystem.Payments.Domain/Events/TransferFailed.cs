using Otus.PaymentSystem.SharedKernel.Events;

namespace Otus.PaymentSystem.Payments.Domain.Events;

public record TransferFailed(
    Guid TransferId,
    string ErrorCode,
    string ErrorMessage,
    DateTimeOffset Timestamp
) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public Guid CorrelationId { get; init; } = Guid.NewGuid();
    public Guid? CausationId { get; init; }
    public string ContextName => "Payments";
    public string RoutingKey => "payment.transfer.failed";
}
