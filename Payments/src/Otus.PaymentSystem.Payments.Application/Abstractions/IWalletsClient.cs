using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Abstractions;

public interface IWalletsClient
{
    Task<Guid> GetSourceWalletIdAsync(string accessToken, Guid correlationId, CancellationToken ct = default);
    Task<WalletHoldResult> PlaceHoldAsync(Guid walletId, Transfer transfer, string accessToken, Guid correlationId, CancellationToken ct = default);
    Task ConfirmHoldAsync(Guid holdId, string accessToken, Guid correlationId, CancellationToken ct = default);
    Task ReleaseHoldAsync(Guid holdId, string accessToken, Guid correlationId, CancellationToken ct = default);
}
