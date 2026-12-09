namespace Otus.PaymentSystem.Payments.Domain.Aggregates;

public enum IdempotencyState
{
    InProgress = 0,
    Completed = 1
}
