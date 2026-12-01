using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Application.Services;
using Otus.PaymentSystem.Payments.Application.Tests.Fakes;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.Events;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;

namespace Otus.PaymentSystem.Payments.Application.Tests;

public class TransferOrchestratorTests
{
    private static readonly Guid From = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid To = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid WalletId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid HoldId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private readonly InMemoryTransferRepository _transfers = new();
    private readonly InMemoryOutboxRepository _outbox = new();
    private readonly InMemoryTransferAuditRepository _audit = new();
    private readonly CountingUnitOfWork _unitOfWork = new();
    private readonly IWalletsClient _wallets = Substitute.For<IWalletsClient>();
    private readonly IFraudClient _fraud = Substitute.For<IFraudClient>();

    [Fact]
    public async Task Process_HeldTransferAndApprove_CompletesAndPublishesEvent()
    {
        var transfer = CreateHeld();
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(FraudDecision.Approve);

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Completed, transfer.Status);
        await _wallets.Received(1).ConfirmHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        Assert.Contains(_outbox.Messages, message => message.EventType == nameof(TransferCompleted));
    }

    [Fact]
    public async Task Process_CreatedAndApprove_HoldsThenCompletes()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());
        _wallets.GetSourceWalletIdAsync("token", Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(WalletId);
        _wallets.PlaceHoldAsync(WalletId, Arg.Any<Transfer>(), "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new WalletHoldResult(HoldId, WalletId, "Active"));
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(FraudDecision.Approve);

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Completed, transfer.Status);
        await _wallets.Received(1).PlaceHoldAsync(WalletId, Arg.Any<Transfer>(), "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _wallets.Received(1).ConfirmHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Process_CreatedAndApprove_WritesAuditTrailAndOutboxInSingleSaves()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());
        transfer.ClearEvents();
        _wallets.GetSourceWalletIdAsync("token", Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(WalletId);
        _wallets.PlaceHoldAsync(WalletId, Arg.Any<Transfer>(), "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new WalletHoldResult(HoldId, WalletId, "Active"));
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(FraudDecision.Approve);

        await ProcessAsync(transfer);

        // Каждый переход — один SaveChanges: transfer, outbox и аудит пишутся атомарно.
        Assert.Equal(2, _unitOfWork.SaveCount);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.Equal("TransferHeld", _audit.Entries[0].EventType);
        Assert.Equal("Created", _audit.Entries[0].FromStatus);
        Assert.Equal("Held", _audit.Entries[0].ToStatus);
        Assert.Equal("TransferCompleted", _audit.Entries[1].EventType);
        Assert.Equal("Held", _audit.Entries[1].FromStatus);
        Assert.Equal("Completed", _audit.Entries[1].ToStatus);
        Assert.Equal(From, _audit.Entries[1].ActorUserId);
        // В outbox — только публикуемые события: холд не публикуется (architecture.ru.md, раздел 5).
        Assert.Contains(_outbox.Messages, message => message.EventType == nameof(TransferCompleted));
        Assert.DoesNotContain(_outbox.Messages, message => message.EventType == "TransferHeld");
    }

    [Fact]
    public async Task Process_InsufficientFunds_FailsWithoutConfirm()
    {
        var transfer = Transfer.Create(From, To, Money.Create(100m, "RUB"), Guid.NewGuid());
        _wallets.GetSourceWalletIdAsync("token", Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(WalletId);
        _wallets.PlaceHoldAsync(WalletId, Arg.Any<Transfer>(), "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns<Task<WalletHoldResult>>(_ => throw new WalletOperationException(409, "InsufficientFunds", "Not enough funds."));

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Failed, transfer.Status);
        Assert.Equal("WalletHoldRejected", transfer.FailureCode);
        await _wallets.DidNotReceiveWithAnyArgs().ConfirmHoldAsync(default, default!, default, default);
        Assert.Contains(_outbox.Messages, message => message.EventType == nameof(TransferFailed));
    }

    [Fact]
    public async Task Process_FraudBlock_ReleasesAndFails()
    {
        var transfer = CreateHeld();
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(FraudDecision.Block);

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Failed, transfer.Status);
        Assert.Equal("FraudBlocked", transfer.FailureCode);
        await _wallets.Received(1).ReleaseHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _wallets.DidNotReceiveWithAnyArgs().ConfirmHoldAsync(default, default!, default, default);
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal("TransferFailed", audit.EventType);
        Assert.Equal("Held", audit.FromStatus);
        Assert.Equal("Failed", audit.ToStatus);
        Assert.Equal("FraudBlocked", audit.FailureCode);
    }

    [Fact]
    public async Task Process_FraudUnavailableWithoutThreshold_BlocksEverything()
    {
        var transfer = CreateHeld();
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns<Task<FraudDecision>>(_ => throw new FraudUnavailableException("down"));
        _fraud.GetFallbackThresholdAsync(Arg.Any<CancellationToken>())
            .Returns<Task<decimal?>>(_ => throw new FraudUnavailableException("down"));

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Failed, transfer.Status);
        Assert.Equal("FallbackBlocked", transfer.FailureCode);
        await _wallets.Received(1).ReleaseHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Process_FraudUnavailableWithHighThreshold_ApprovesSmallTransfer()
    {
        var transfer = CreateHeld(amount: 100m);
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns<Task<FraudDecision>>(_ => throw new FraudUnavailableException("down"));
        _fraud.GetFallbackThresholdAsync(Arg.Any<CancellationToken>()).Returns(1000m);

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Completed, transfer.Status);
    }

    [Fact]
    public async Task Process_ConfirmAlwaysFails_GoesToConfirming()
    {
        var transfer = CreateHeld();
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(FraudDecision.Approve);
        _wallets.ConfirmHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new WalletOperationException(500, "WalletUnavailable", "down"));

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Confirming, transfer.Status);
        await _wallets.Received(2).ConfirmHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal("TransferConfirming", audit.EventType);
        Assert.Equal("Held", audit.FromStatus);
        Assert.Equal("Confirming", audit.ToStatus);
        Assert.Equal("WalletConfirmUnknown", audit.FailureCode);
    }

    [Fact]
    public async Task Process_ReleaseConflict_GoesToConfirming()
    {
        var transfer = CreateHeld();
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(FraudDecision.Block);
        _wallets.ReleaseHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new WalletOperationException(409, "WalletConflict", "released already"));

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Confirming, transfer.Status);
    }

    [Fact]
    public async Task Process_ReleaseTransientFailure_FailsWithCleanupHint()
    {
        var transfer = CreateHeld();
        _fraud.CheckAsync(Arg.Any<Transfer>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(FraudDecision.Block);
        _wallets.ReleaseHoldAsync(HoldId, "token", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new WalletOperationException(503, "WalletUnavailable", "down"));

        await ProcessAsync(transfer);

        Assert.Equal(TransferStatus.Failed, transfer.Status);
        Assert.Equal("HoldReleaseFailed", transfer.FailureCode);
    }

    private async Task ProcessAsync(Transfer transfer)
    {
        _transfers.Transfers.Add(transfer);
        var orchestrator = new TransferOrchestrator(
            _transfers,
            _outbox,
            _audit,
            _unitOfWork,
            _wallets,
            _fraud,
            NullLogger<TransferOrchestrator>.Instance);
        await orchestrator.ProcessAsync(new TransferWorkItem(transfer.Id, "token", Guid.NewGuid()), CancellationToken.None);
    }

    private static Transfer CreateHeld(decimal amount = 100m)
    {
        var transfer = Transfer.Create(From, To, Money.Create(amount, "RUB"), Guid.NewGuid());
        transfer.MarkHeld(HoldId, WalletId, Guid.NewGuid());
        transfer.ClearEvents();
        return transfer;
    }
}
