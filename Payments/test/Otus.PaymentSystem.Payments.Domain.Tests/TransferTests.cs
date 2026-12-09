using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.Errors;
using Otus.PaymentSystem.Payments.Domain.Exceptions;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;

namespace Otus.PaymentSystem.Payments.Domain.Tests;

public class TransferTests
{
    private static readonly Guid From = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid To = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Create_ValidParameters_StatusCreatedAndEventRaised()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());

        Assert.Equal(TransferStatus.Created, transfer.Status);
        Assert.Equal(From, transfer.FromUserId);
        Assert.Equal(To, transfer.ToUserId);
        Assert.Single(transfer.Events);
        Assert.Equal(0, transfer.Version);
    }

    [Fact]
    public void Create_SelfTransfer_Throws()
    {
        var exception = Assert.Throws<DomainException>(
            () => Transfer.Create(From, From, Money.Create(100m, "RUB"), Guid.NewGuid()));
        Assert.Equal(DomainError.Validation, exception.Error);
    }

    [Fact]
    public void Create_ZeroAmount_Throws()
    {
        Assert.Throws<DomainException>(
            () => Transfer.Create(From, To, Money.Create(0m, "RUB"), Guid.NewGuid()));
    }

    [Fact]
    public void MarkHeld_FromCreated_SetsHoldAndWallet()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());
        var holdId = Guid.NewGuid();
        var walletId = Guid.NewGuid();

        transfer.MarkHeld(holdId, walletId, Guid.NewGuid());

        Assert.Equal(TransferStatus.Held, transfer.Status);
        Assert.Equal(holdId, transfer.HoldId);
        Assert.Equal(walletId, transfer.SourceWalletId);
        Assert.Equal(1, transfer.Version);
    }

    [Fact]
    public void Complete_FromHeld_SetsCompletedAndRaisesEvent()
    {
        var transfer = CreateHeld();

        transfer.Complete(Guid.NewGuid());

        Assert.Equal(TransferStatus.Completed, transfer.Status);
        Assert.NotNull(transfer.CompletedAt);
        Assert.Single(transfer.Events);
    }

    [Fact]
    public void Complete_WithoutHold_ThrowsConflict()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());

        var exception = Assert.Throws<DomainException>(() => transfer.Complete(Guid.NewGuid()));
        Assert.Equal(DomainError.Conflict, exception.Error);
    }

    [Fact]
    public void Complete_Twice_ThrowsConflict()
    {
        var transfer = CreateHeld();
        transfer.Complete(Guid.NewGuid());

        Assert.Throws<DomainException>(() => transfer.Complete(Guid.NewGuid()));
    }

    [Fact]
    public void Fail_FromHeld_MovesToFailed()
    {
        var transfer = CreateHeld();

        transfer.Fail("FraudBlocked", "Blocked", Guid.NewGuid());

        Assert.Equal(TransferStatus.Failed, transfer.Status);
        Assert.Equal("FraudBlocked", transfer.FailureCode);
        Assert.Single(transfer.Events);
    }

    [Fact]
    public void Fail_AfterCompleted_ThrowsConflict()
    {
        var transfer = CreateHeld();
        transfer.Complete(Guid.NewGuid());

        Assert.Throws<DomainException>(() => transfer.Fail("x", "y", Guid.NewGuid()));
    }

    [Fact]
    public void MarkConfirming_FromHeld_SetsUnknownState()
    {
        var transfer = CreateHeld();

        transfer.MarkConfirming();

        Assert.Equal(TransferStatus.Confirming, transfer.Status);
        Assert.Equal("WalletConfirmUnknown", transfer.FailureCode);
    }

    [Fact]
    public void MarkConfirming_FromCreated_ThrowsConflict()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());

        Assert.Throws<DomainException>(() => transfer.MarkConfirming());
    }

    private static Transfer CreateHeld()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());
        transfer.MarkHeld(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        transfer.ClearEvents();
        return transfer;
    }
}
