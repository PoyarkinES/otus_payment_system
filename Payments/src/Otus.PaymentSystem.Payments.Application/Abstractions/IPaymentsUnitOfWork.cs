namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface IPaymentsUnitOfWork
{
    Task SaveChangesAsync(CancellationToken ct = default);
}
