namespace Otus.PaymentSystem.Payments.Application.Exceptions;

public sealed class FraudUnavailableException : Exception
{
    public FraudUnavailableException(string message) : base(message)
    {
    }

    public FraudUnavailableException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
