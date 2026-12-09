namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface IUserEligibilityCache
{
    Task<bool?> GetAsync(Guid userId, CancellationToken ct = default);
    Task SetAsync(Guid userId, bool eligible, CancellationToken ct = default);
}
