namespace Otus.PaymentSystem.Payments.Application.Exceptions;

public sealed class TransferConcurrencyException : Exception
{
    public TransferConcurrencyException(string message) : base(message)
    {
    }

    public TransferConcurrencyException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
