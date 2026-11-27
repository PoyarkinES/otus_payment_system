namespace Otus.PaymentSystem.Payments.Application.Contracts;

public sealed record CreateTransferResult(int HttpStatus, string Body, Guid? TransferId = null, bool Replayed = false);
