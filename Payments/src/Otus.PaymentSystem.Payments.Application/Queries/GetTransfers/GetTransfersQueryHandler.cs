using MediatR;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;

namespace Otus.PaymentSystem.Payments.Application.Queries.GetTransfers;

public sealed class GetTransfersQueryHandler(ITransferRepository transfers)
    : IRequestHandler<GetTransfersQuery, IReadOnlyCollection<TransferDto>>
{
    public async Task<IReadOnlyCollection<TransferDto>> Handle(GetTransfersQuery request, CancellationToken cancellationToken)
    {
        var items = await transfers.GetByUserAsync(request.RequestingUserId, request.Limit, cancellationToken);
        return items.Select(TransferDto.From).ToArray();
    }
}
