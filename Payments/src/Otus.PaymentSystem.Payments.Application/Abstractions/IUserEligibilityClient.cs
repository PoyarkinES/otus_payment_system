using Otus.PaymentSystem.Payments.Application.Contracts;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface IUserEligibilityClient
{
    Task<UserEligibilityResult> CheckAsync(Guid userId, string accessToken, Guid correlationId, CancellationToken ct = default);
}
