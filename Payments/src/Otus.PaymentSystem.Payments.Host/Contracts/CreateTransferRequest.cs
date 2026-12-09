namespace Otus.PaymentSystem.Payments.Host.Contracts;

public sealed record CreateTransferRequest(Guid ToUserId, decimal Amount, string Currency);
