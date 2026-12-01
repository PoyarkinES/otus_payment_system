using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Commands.CreateTransfer;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Application.Tests.Fakes;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.Events;

namespace Otus.PaymentSystem.Payments.Application.Tests;

public class CreateTransferCommandHandlerTests
{
    private static readonly Guid From = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid To = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly InMemoryIdempotencyRepository _idempotency = new();
    private readonly InMemoryTransferRepository _transfers = new();
    private readonly InMemoryOutboxRepository _outbox = new();
    private readonly InMemoryTransferAuditRepository _audit = new();
    private readonly CountingUnitOfWork _unitOfWork = new();
    private readonly CapturingWorkChannel _channel = new();

    [Fact]
    public async Task Handle_NewRequest_ReturnsAcceptedAndPersistsTransferAndOutbox()
    {
        var handler = CreateHandler();

        var result = await handler.Handle(Command("key-1"), CancellationToken.None);

        Assert.Equal(202, result.HttpStatus);
        Assert.NotNull(result.TransferId);
        Assert.Single(_transfers.Transfers);
        Assert.Equal(TransferStatus.Created, _transfers.Transfers[0].Status);
        Assert.Contains(_outbox.Messages, message => message.EventType == nameof(TransferCreated));
        Assert.Single(_channel.Items);
        Assert.Equal(IdempotencyState.Completed, _idempotency.Records[0].State);
    }

    [Fact]
    public async Task Handle_NewRequest_AddsAuditEntryAtomicallyWithTransfer()
    {
        var handler = CreateHandler();

        await handler.Handle(Command("key-1"), CancellationToken.None);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(_transfers.Transfers[0].Id, entry.TransferId);
        Assert.Equal(From, entry.ActorUserId);
        Assert.Equal("TransferCreated", entry.EventType);
        Assert.Null(entry.FromStatus);
        Assert.Equal("Created", entry.ToStatus);
        // Аудит, outbox и transfer сохраняются одним SaveChanges — единая транзакция.
        Assert.Equal(2, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Handle_SameKeySameParameters_ReplaysStoredResult()
    {
        var handler = CreateHandler();
        var first = await handler.Handle(Command("key-1"), CancellationToken.None);

        var second = await handler.Handle(Command("key-1"), CancellationToken.None);

        Assert.Equal(202, second.HttpStatus);
        Assert.Equal(first.Body, second.Body);
        Assert.True(second.Replayed);
        Assert.Single(_transfers.Transfers);
    }

    [Fact]
    public async Task Handle_SameKeyDifferentParameters_ReturnsConflict()
    {
        var handler = CreateHandler();
        await handler.Handle(Command("key-1"), CancellationToken.None);

        var second = await handler.Handle(Command("key-1", amount: 500m), CancellationToken.None);

        Assert.Equal(409, second.HttpStatus);
        Assert.Contains("IdempotencyKeyReused", second.Body);
        Assert.Single(_transfers.Transfers);
    }

    [Fact]
    public async Task Handle_InvalidAmount_Returns400AndStoresError()
    {
        var handler = CreateHandler();

        var first = await handler.Handle(Command("key-1", amount: -5m), CancellationToken.None);

        Assert.Equal(400, first.HttpStatus);
        Assert.Empty(_transfers.Transfers);

        var replay = await handler.Handle(Command("key-1", amount: -5m), CancellationToken.None);
        Assert.Equal(400, replay.HttpStatus);
        Assert.True(replay.Replayed);
    }

    [Fact]
    public async Task Handle_SelfTransfer_Returns400()
    {
        var handler = CreateHandler();

        var result = await handler.Handle(new CreateTransferCommand(
            From, From, 100m, "RUB", "key-1", "token", Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(400, result.HttpStatus);
        Assert.Empty(_transfers.Transfers);
    }

    [Fact]
    public async Task Handle_RecipientNotFound_Returns404()
    {
        var handler = CreateHandler(eligible: false);

        var result = await handler.Handle(Command("key-1"), CancellationToken.None);

        Assert.Equal(404, result.HttpStatus);
        Assert.Contains("RecipientNotFound", result.Body);
        Assert.Empty(_transfers.Transfers);
    }

    [Fact]
    public async Task Handle_ConcurrentSaveConflict_ReplaysWinnerAndRejectsDifferentRequest()
    {
        var handler = CreateHandler();
        await handler.Handle(Command("key-1"), CancellationToken.None);
        var winner = Assert.Single(_idempotency.Records);

        // Имитируем гонку: вторая копия не видит запись победителя до первого Get,
        // уникальный индекс отклоняет её запись на SaveChanges, а повторный Get
        // уже находит запись победителя (с другим хешем запроса).
        var gets = 0;
        var racingRepo = new InMemoryIdempotencyRepository
        {
            OverrideGet = (_, _) => ++gets == 1 ? null : winner
        };
        var racing = new CreateTransferCommandHandler(
            racingRepo,
            new InMemoryTransferRepository(),
            new InMemoryOutboxRepository(),
            new InMemoryTransferAuditRepository(),
            new CountingUnitOfWork { OnSave = _ => new IdempotencyConflictException("duplicate") },
            Substitute.For<IUserEligibilityCache>(),
            Substitute.For<IUserEligibilityClient>(),
            Substitute.For<ITransferWorkChannel>(),
            TimeProvider.System,
            NullLogger<CreateTransferCommandHandler>.Instance);

        var result = await racing.Handle(Command("key-1", amount: 200m), CancellationToken.None);

        Assert.Equal(409, result.HttpStatus);
        Assert.Contains("IdempotencyKeyReused", result.Body);
    }

    private CreateTransferCommandHandler CreateHandler(bool eligible = true)
    {
        var cache = Substitute.For<IUserEligibilityCache>();
        cache.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((bool?)null);
        var client = Substitute.For<IUserEligibilityClient>();
        client.CheckAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new UserEligibilityResult(eligible, eligible, eligible ? "Active" : null));

        return new CreateTransferCommandHandler(
            _idempotency,
            _transfers,
            _outbox,
            _audit,
            _unitOfWork,
            cache,
            client,
            _channel,
            TimeProvider.System,
            NullLogger<CreateTransferCommandHandler>.Instance);
    }

    private static CreateTransferCommand Command(string key, decimal amount = 100m) =>
        new(From, To, amount, "RUB", key, "token", Guid.NewGuid());
}
