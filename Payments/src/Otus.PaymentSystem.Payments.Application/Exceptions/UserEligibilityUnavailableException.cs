namespace Otus.PaymentSystem.Payments.Application.Exceptions;

public sealed class UserEligibilityUnavailableException : Exception
{
    public UserEligibilityUnavailableException(string message) : base(message)
    {
    }

    public UserEligibilityUnavailableException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
