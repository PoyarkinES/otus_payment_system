using Otus.PaymentSystem.Payments.Domain.Exceptions;

namespace Otus.PaymentSystem.Payments.Domain.Aggregates;

public sealed class TransferAuditEntry
{
    public Guid Id { get; private set; }
    public Guid TransferId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public string? FromStatus { get; private set; }
    public string ToStatus { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public string? FailureCode { get; private set; }
    public string? FailureMessage { get; private set; }
    public Guid CorrelationId { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }

    private TransferAuditEntry()
    {
    }

    public static TransferAuditEntry Create(Transfer transfer, TransferStatus? fromStatus, Guid correlationId)
    {
        return new TransferAuditEntry
        {
            Id = Guid.NewGuid(),
            TransferId = transfer.Id,
            ActorUserId = transfer.FromUserId,
            EventType = MapEventType(transfer.Status),
            FromStatus = fromStatus?.ToString(),
            ToStatus = transfer.Status.ToString(),
            Amount = transfer.Amount,
            Currency = transfer.Currency,
            FailureCode = transfer.FailureCode,
            FailureMessage = transfer.FailureMessage,
            CorrelationId = correlationId,
            OccurredAt = DateTimeOffset.UtcNow
        };
    }

    private static string MapEventType(TransferStatus status) => status switch
    {
        TransferStatus.Created => "TransferCreated",
        TransferStatus.Held => "TransferHeld",
        TransferStatus.Completed => "TransferCompleted",
        TransferStatus.Failed => "TransferFailed",
        TransferStatus.Confirming => "TransferConfirming",
        _ => throw new DomainException($"Неизвестный статус перевода {status}.")
    };
}
