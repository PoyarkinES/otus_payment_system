namespace Otus.PaymentSystem.Payments.Application.Contracts;

// AccessToken lives only in this in-memory work item; it is never persisted or logged.
public sealed record TransferWorkItem(Guid TransferId, string AccessToken, Guid CorrelationId);
