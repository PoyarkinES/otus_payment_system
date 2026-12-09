using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Contracts;

public sealed record TransferDto(
    Guid Id,
    Guid FromUserId,
    Guid ToUserId,
    Guid? SourceWalletId,
    Guid? HoldId,
    decimal Amount,
    string Currency,
    string Status,
    string? FailureCode,
    string? FailureMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt)
{
    public static TransferDto From(Transfer transfer) => new(
        transfer.Id,
        transfer.FromUserId,
        transfer.ToUserId,
        transfer.SourceWalletId,
        transfer.HoldId,
        transfer.Amount,
        transfer.Currency,
        transfer.Status.ToString(),
        transfer.FailureCode,
        transfer.FailureMessage,
        transfer.CreatedAt,
        transfer.UpdatedAt,
        transfer.CompletedAt);
}
