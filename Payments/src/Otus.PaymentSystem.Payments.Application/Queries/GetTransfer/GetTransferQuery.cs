using MediatR;
using Otus.PaymentSystem.Payments.Application.Contracts;

namespace Otus.PaymentSystem.Payments.Application.Queries.GetTransfer;

public sealed record GetTransferQuery(Guid TransferId, Guid RequestingUserId) : IRequest<TransferDto>;
