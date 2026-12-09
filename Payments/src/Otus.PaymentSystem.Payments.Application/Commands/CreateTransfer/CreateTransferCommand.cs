using MediatR;
using Otus.PaymentSystem.Payments.Application.Contracts;

namespace Otus.PaymentSystem.Payments.Application.Commands.CreateTransfer;

public sealed record CreateTransferCommand(
    Guid FromUserId,
    Guid ToUserId,
    decimal Amount,
    string Currency,
    string IdempotencyKey,
    string AccessToken,
    Guid CorrelationId) : IRequest<CreateTransferResult>;
