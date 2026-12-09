using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface IFraudClient
{
    Task<FraudDecision> CheckAsync(Transfer transfer, string accessToken, Guid correlationId, CancellationToken ct = default);
    Task<decimal?> GetFallbackThresholdAsync(CancellationToken ct = default);
}
