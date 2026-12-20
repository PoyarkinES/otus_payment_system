using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediatR;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.Exceptions;
using Otus.PaymentSystem.Payments.Domain.ValueObjects;

namespace Otus.PaymentSystem.Payments.Application.Commands.CreateTransfer;

public sealed class CreateTransferCommandHandler(
    IIdempotencyRepository idempotency,
    ITransferRepository transfers,
    IOutboxRepository outbox,
    ITransferAuditRepository audit,
    IPaymentsUnitOfWork unitOfWork,
    IUserEligibilityCache eligibilityCache,
    IUserEligibilityClient eligibilityClient,
    ITransferWorkChannel workChannel,
    TimeProvider timeProvider,
    ILogger<CreateTransferCommandHandler> logger)
    : IRequestHandler<CreateTransferCommand, CreateTransferResult>
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task<CreateTransferResult> Handle(CreateTransferCommand request, CancellationToken cancellationToken)
    {
        var requestHash = HashRequest(request);
        var existing = await idempotency.GetAsync(request.FromUserId, request.IdempotencyKey, cancellationToken);
        if (existing is not null)
            return Replay(existing, requestHash, request.CorrelationId);

        var now = timeProvider.GetUtcNow();
        var record = IdempotencyRecord.Start(request.FromUserId, request.IdempotencyKey, requestHash, now);
        await idempotency.AddAsync(record, cancellationToken);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (IdempotencyConflictException)
        {
            existing = await idempotency.GetAsync(request.FromUserId, request.IdempotencyKey, cancellationToken);
            if (existing is null)
                throw;
            return Replay(existing, requestHash, request.CorrelationId);
        }

        Money money;
        try
        {
            if (request.FromUserId == Guid.Empty || request.ToUserId == Guid.Empty)
                throw new DomainException("Идентификаторы отправителя и получателя обязательны.");
            if (request.FromUserId == request.ToUserId)
                throw new DomainException("Нельзя переводить средства самому себе.");
            money = Money.Create(request.Amount, request.Currency);
            if (money.Amount <= 0)
                throw new DomainException("Сумма перевода должна быть положительной.");
        }
        catch (DomainException exception)
        {
            return await CompleteFailureAsync(record, 400, "InvalidTransfer", exception.Message, request.CorrelationId, cancellationToken);
        }

        bool eligible;
        try
        {
            var cached = await eligibilityCache.GetAsync(request.ToUserId, cancellationToken);
            if (cached.HasValue)
            {
                eligible = cached.Value;
            }
            else
            {
                var result = await eligibilityClient.CheckAsync(request.ToUserId, request.AccessToken, request.CorrelationId, cancellationToken);
                eligible = result.Exists && result.Eligible;
                try
                {
                    await eligibilityCache.SetAsync(request.ToUserId, eligible, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning(exception, "Recipient eligibility cache write failed for {RecipientUserId}", request.ToUserId);
                }
            }
        }
        catch (UserEligibilityUnavailableException exception)
        {
            logger.LogWarning(exception, "Recipient eligibility service unavailable for {RecipientUserId}", request.ToUserId);
            return await CompleteFailureAsync(record, 503, "RecipientValidationUnavailable", "Сервис проверки получателя недоступен.", request.CorrelationId, cancellationToken);
        }

        if (!eligible)
            return await CompleteFailureAsync(record, 404, "RecipientNotFound", "Получатель не найден или недоступен.", request.CorrelationId, cancellationToken);

        var transfer = Transfer.Create(request.FromUserId, request.ToUserId, money, request.CorrelationId);
        await transfers.AddAsync(transfer, cancellationToken);
        foreach (var domainEvent in transfer.Events)
            await outbox.AddAsync(OutboxMessage.Create(domainEvent), cancellationToken);
        await audit.AddAsync(TransferAuditEntry.Create(transfer, fromStatus: null, request.CorrelationId), cancellationToken);

        var responseBody = JsonSerializer.Serialize(new
        {
            transferId = transfer.Id,
            status = transfer.Status.ToString()
        }, SerializerOptions);

        record.CompleteAccepted(transfer.Id, responseBody, timeProvider.GetUtcNow());
        await unitOfWork.SaveChangesAsync(cancellationToken);
        transfer.ClearEvents();

        try
        {
            await workChannel.EnqueueAsync(new TransferWorkItem(transfer.Id, request.AccessToken, request.CorrelationId), CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Transfer {TransferId} was saved but could not be queued", transfer.Id);
        }

        return new CreateTransferResult(202, responseBody, transfer.Id);
    }

    private static CreateTransferResult Replay(IdempotencyRecord record, string requestHash, Guid correlationId)
    {
        if (!string.Equals(record.RequestHash, requestHash, StringComparison.Ordinal))
        {
            var problem = ProblemResponse.Create(409, "IdempotencyKeyReused", "Ключ идемпотентности уже использован с другим запросом.", correlationId);
            return new CreateTransferResult(409, problem.ToJson(), record.TransferId, true);
        }

        if (record.State == IdempotencyState.InProgress)
        {
            var problem = ProblemResponse.Create(409, "IdempotencyRequestInProgress", "Предыдущий запрос с этим ключом ещё обрабатывается.", correlationId);
            return new CreateTransferResult(409, problem.ToJson(), record.TransferId, true);
        }

        return new CreateTransferResult(record.HttpStatus, record.ResponseBody ?? string.Empty, record.TransferId, true);
    }

    private async Task<CreateTransferResult> CompleteFailureAsync(
        IdempotencyRecord record,
        int status,
        string code,
        string detail,
        Guid correlationId,
        CancellationToken cancellationToken)
    {
        var problem = ProblemResponse.Create(status, code, detail, correlationId);
        record.CompleteFailure(status, code, problem.ToJson(), timeProvider.GetUtcNow());
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new CreateTransferResult(status, problem.ToJson());
    }

    private static string HashRequest(CreateTransferCommand request)
    {
        var payload = JsonSerializer.Serialize(new
        {
            request.FromUserId,
            request.ToUserId,
            request.Amount,
            request.Currency
        }, SerializerOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }
}
