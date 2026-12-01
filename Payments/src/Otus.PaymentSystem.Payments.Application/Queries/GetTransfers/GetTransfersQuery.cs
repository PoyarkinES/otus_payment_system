using MediatR;
using Otus.PaymentSystem.Payments.Application.Contracts;

namespace Otus.PaymentSystem.Payments.Application.Queries.GetTransfers;

public sealed record GetTransfersQuery(Guid RequestingUserId, int Limit) : IRequest<IReadOnlyCollection<TransferDto>>;
