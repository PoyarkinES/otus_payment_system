using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;

namespace Otus.PaymentSystem.Payments.Domain.Tests;

public class TransferAuditEntryTests
{
    private static readonly Guid From = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid To = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CorrelationId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Create_ForCreatedTransfer_MapsEventAndNullFromStatus()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), CorrelationId);

        var entry = TransferAuditEntry.Create(transfer, fromStatus: null, CorrelationId);

        Assert.Equal(transfer.Id, entry.TransferId);
        Assert.Equal(From, entry.ActorUserId);
        Assert.Equal("TransferCreated", entry.EventType);
        Assert.Null(entry.FromStatus);
        Assert.Equal("Created", entry.ToStatus);
        Assert.Equal(100m, entry.Amount);
        Assert.Equal("RUB", entry.Currency);
        Assert.Equal(CorrelationId, entry.CorrelationId);
    }

    [Theory]
    [InlineData("Held", "TransferHeld")]
    [InlineData("Completed", "TransferCompleted")]
    [InlineData("Confirming", "TransferConfirming")]
    [InlineData("Failed", "TransferFailed")]
    public void Create_ForEachStatus_MapsEventType(string toStatus, string expectedEventType)
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), CorrelationId);
        TransferStatus? fromStatus;
        switch (toStatus)
        {
            case "Failed":
                transfer.Fail("FraudBlocked", "Заблокирован.", CorrelationId);
                fromStatus = TransferStatus.Created;
                break;
            default:
                transfer.MarkHeld(Guid.NewGuid(), Guid.NewGuid(), CorrelationId);
                fromStatus = TransferStatus.Held;
                break;
        }

        if (toStatus == "Completed")
            transfer.Complete(CorrelationId);
        else if (toStatus == "Confirming")
            transfer.MarkConfirming();

        var entry = TransferAuditEntry.Create(transfer, fromStatus, CorrelationId);

        Assert.Equal(expectedEventType, entry.EventType);
        Assert.Equal(fromStatus.ToString(), entry.FromStatus);
        Assert.Equal(toStatus, entry.ToStatus);
    }
}
