namespace Otus.PaymentSystem.Payments.Domain.Errors;

public enum DomainError
{
    Validation = 0,
    NotFound = 1,
    Conflict = 2,
    Unauthorized = 3,
    Forbidden = 4,
    Unavailable = 5
}
