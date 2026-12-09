using Otus.PaymentSystem.Payments.Domain.Exceptions;

namespace Otus.PaymentSystem.Payments.Domain.ValueObjects;

public sealed record Money
{
    public decimal Amount { get; }
    public string Currency { get; }

    private Money(decimal amount, string currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public static Money Create(decimal amount, string currency)
    {
        if (amount < 0)
            throw new DomainException("Сумма не может быть отрицательной.");
        if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3)
            throw new DomainException("Валюта должна содержать трёхбуквенный код.");
        if (!string.Equals(currency, "RUB", StringComparison.OrdinalIgnoreCase))
            throw new DomainException("В MVP поддерживается только RUB.");
        if (decimal.Round(amount, 4) != amount)
            throw new DomainException("Сумма не может иметь больше 4 знаков после запятой.");

        return new Money(amount, currency.ToUpperInvariant());
    }
}
