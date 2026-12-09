using MediatR;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Domain.Errors;
using Otus.PaymentSystem.Payments.Domain.Exceptions;

namespace Otus.PaymentSystem.Payments.Application.Queries.GetTransfer;

public sealed class GetTransferQueryHandler(ITransferRepository transfers)
    : IRequestHandler<GetTransferQuery, TransferDto>
{
    public async Task<TransferDto> Handle(GetTransferQuery request, CancellationToken cancellationToken)
    {
        var transfer = await transfers.GetAsync(request.TransferId, cancellationToken);
        if (transfer is null)
            throw new DomainException("Перевод не найден.", DomainError.NotFound);
        if (transfer.FromUserId != request.RequestingUserId)
            throw new DomainException("Доступ к чужому переводу запрещён.", DomainError.Forbidden);

        return TransferDto.From(transfer);
    }
}
