using Otus.PaymentSystem.Payments.Domain.Events;
using Otus.PaymentSystem.Payments.Domain.Exceptions;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;

namespace Otus.PaymentSystem.Payments.Domain.Tests;

public class MoneyTests
{
    [Fact]
    public void Create_ValidRub_Ok()
    {
        var money = Money.Create(12.3456m, "rub");

        Assert.Equal(12.3456m, money.Amount);
        Assert.Equal("RUB", money.Currency);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1.00001)]
    public void Create_InvalidAmount_Throws(decimal amount)
    {
        Assert.Throws<DomainException>(() => Money.Create(amount, "RUB"));
    }

    [Fact]
    public void Create_UnsupportedCurrency_Throws()
    {
        Assert.Throws<DomainException>(() => Money.Create(10m, "USD"));
    }
}
