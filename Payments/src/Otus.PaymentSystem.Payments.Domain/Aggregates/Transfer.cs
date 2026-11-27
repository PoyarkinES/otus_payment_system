using Otus.PaymentSystem.Payments.Domain.Errors;
using Otus.PaymentSystem.Payments.Domain.Events;
using Otus.PaymentSystem.Payments.Domain.Exceptions;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;
using Otus.PaymentSystem.SharedKernel.Events;

namespace Otus.PaymentSystem.Payments.Domain.Aggregates;

public sealed class Transfer
{
    private readonly List<IApplicationEvent> _events = [];

    public Guid Id { get; private set; }
    public Guid FromUserId { get; private set; }
    public Guid ToUserId { get; private set; }
    public Guid? SourceWalletId { get; private set; }
    public Guid? HoldId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "RUB";
    public TransferStatus Status { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureMessage { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public int Version { get; private set; }
    public IReadOnlyCollection<IApplicationEvent> Events => _events.AsReadOnly();

    private Transfer()
    {
    }

    private Transfer(Guid fromUserId, Guid toUserId, Money money)
    {
        if (fromUserId == Guid.Empty || toUserId == Guid.Empty)
            throw new DomainException("Идентификаторы отправителя и получателя обязательны.");
        if (fromUserId == toUserId)
            throw new DomainException("Нельзя переводить средства самому себе.");
        if (money.Amount <= 0)
            throw new DomainException("Сумма перевода должна быть положительной.");

        Id = Guid.NewGuid();
        FromUserId = fromUserId;
        ToUserId = toUserId;
        Amount = money.Amount;
        Currency = money.Currency;
        Status = TransferStatus.Created;
        CreatedAt = DateTimeOffset.UtcNow;
        UpdatedAt = CreatedAt;
    }

    public static Transfer Create(Guid fromUserId, Guid toUserId, Money money, Guid correlationId)
    {
        var transfer = new Transfer(fromUserId, toUserId, money);
        transfer.Raise(new TransferCreated(
            transfer.Id,
            transfer.FromUserId,
            transfer.ToUserId,
            transfer.Amount,
            transfer.Currency,
            transfer.CreatedAt)
        {
            CorrelationId = correlationId
        });
        return transfer;
    }

    public void MarkHeld(Guid holdId, Guid sourceWalletId, Guid correlationId)
    {
        EnsureStatus(TransferStatus.Created);
        if (holdId == Guid.Empty || sourceWalletId == Guid.Empty)
            throw new DomainException("Холд и кошелёк отправителя обязательны.");

        HoldId = holdId;
        SourceWalletId = sourceWalletId;
        Status = TransferStatus.Held;
        Touch();
    }

    public void Complete(Guid correlationId)
    {
        EnsureStatus(TransferStatus.Held);
        if (HoldId is null)
            throw new DomainException("Нельзя завершить перевод без холда.", DomainError.Conflict);

        Status = TransferStatus.Completed;
        CompletedAt = DateTimeOffset.UtcNow;
        FailureCode = null;
        FailureMessage = null;
        Touch();
        Raise(new TransferCompleted(
            Id,
            FromUserId,
            ToUserId,
            Amount,
            Currency,
            CompletedAt.Value)
        {
            CorrelationId = correlationId
        });
    }

    public void Fail(string code, string message, Guid correlationId)
    {
        if (Status is TransferStatus.Completed or TransferStatus.Failed or TransferStatus.Confirming)
            throw new DomainException("Перевод в терминальном или неизвестном состоянии нельзя пометить ошибкой.", DomainError.Conflict);
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(message))
            throw new DomainException("Код и сообщение ошибки обязательны.");

        Status = TransferStatus.Failed;
        FailureCode = code;
        FailureMessage = message;
        CompletedAt = DateTimeOffset.UtcNow;
        Touch();
        Raise(new TransferFailed(Id, code, message, CompletedAt.Value)
        {
            CorrelationId = correlationId
        });
    }

    public void MarkConfirming()
    {
        EnsureStatus(TransferStatus.Held);
        if (HoldId is null)
            throw new DomainException("Нельзя переводить в Confirming без холда.", DomainError.Conflict);

        Status = TransferStatus.Confirming;
        FailureCode = "WalletConfirmUnknown";
        FailureMessage = "Результат подтверждения холда неизвестен; требуется сверка.";
        Touch();
    }

    public void ClearEvents() => _events.Clear();

    private void EnsureStatus(TransferStatus expected)
    {
        if (Status != expected)
            throw new DomainException($"Ожидалось состояние {expected}, текущее — {Status}.", DomainError.Conflict);
    }

    private void Touch()
    {
        UpdatedAt = DateTimeOffset.UtcNow;
        Version++;
    }

    private void Raise(IApplicationEvent applicationEvent) => _events.Add(applicationEvent);
}
