namespace Otus.PaymentSystem.Payments.Application.Contracts;

public sealed record WalletHoldResult(Guid HoldId, Guid WalletId, string Status);
