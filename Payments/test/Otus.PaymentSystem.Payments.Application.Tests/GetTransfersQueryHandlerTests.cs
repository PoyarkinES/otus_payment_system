using Otus.PaymentSystem.Payments.Application.Queries.GetTransfers;
using Otus.PaymentSystem.Payments.Application.Tests.Fakes;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;

namespace Otus.PaymentSystem.Payments.Application.Tests;

public class GetTransfersQueryHandlerTests
{
    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Recipient = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task Handle_ReturnsOnlyOwnersTransfers_NewestFirst_WithLimit()
    {
        var transfers = new InMemoryTransferRepository();
        var first = Transfer.Create(Owner, Recipient, Money.Create(50m, "RUB"), Guid.NewGuid());
        var second = Transfer.Create(Owner, Recipient, Money.Create(75m, "RUB"), Guid.NewGuid());
        var foreign = Transfer.Create(Other, Recipient, Money.Create(100m, "RUB"), Guid.NewGuid());
        await transfers.AddAsync(first);
        await transfers.AddAsync(second);
        await transfers.AddAsync(foreign);

        var handler = new GetTransfersQueryHandler(transfers);

        var result = await handler.Handle(new GetTransfersQuery(Owner, 1), CancellationToken.None);

        var dto = Assert.Single(result);
        Assert.Equal(second.Id, dto.Id);
        Assert.Equal("Created", dto.Status);
    }

    [Fact]
    public async Task Handle_NoTransfers_ReturnsEmpty()
    {
        var handler = new GetTransfersQueryHandler(new InMemoryTransferRepository());

        var result = await handler.Handle(new GetTransfersQuery(Owner, 20), CancellationToken.None);

        Assert.Empty(result);
    }
}
