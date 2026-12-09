using Otus.PaymentSystem.Payments.Domain.Errors;

namespace Otus.PaymentSystem.Payments.Domain.Exceptions;

public sealed class DomainException(string message, DomainError error = DomainError.Validation) : Exception(message)
{
    public DomainError Error { get; } = error;
}
