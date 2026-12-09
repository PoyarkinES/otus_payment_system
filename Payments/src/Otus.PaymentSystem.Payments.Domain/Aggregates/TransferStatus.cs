namespace Otus.PaymentSystem.Payments.Domain.Aggregates;

public enum TransferStatus
{
    Created = 0,
    Held = 1,
    Completed = 2,
    Failed = 3,
    Confirming = 4
}
