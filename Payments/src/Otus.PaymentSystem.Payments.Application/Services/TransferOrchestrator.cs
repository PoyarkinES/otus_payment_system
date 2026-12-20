using MediatR;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Application.Services;

public sealed class TransferOrchestrator(
    ITransferRepository transfers,
    IOutboxRepository outbox,
    ITransferAuditRepository audit,
    IPaymentsUnitOfWork unitOfWork,
    IWalletsClient wallets,
    IFraudClient fraud,
    ILogger<TransferOrchestrator> logger)
{
    public async Task ProcessAsync(TransferWorkItem item, CancellationToken cancellationToken)
    {
        var transfer = await transfers.GetAsync(item.TransferId, cancellationToken);
        if (transfer is null)
        {
            logger.LogWarning("Transfer {TransferId} was not found for processing", item.TransferId);
            return;
        }

        try
        {
            if (transfer.Status == TransferStatus.Created)
                await PlaceHoldAsync(transfer, item, cancellationToken);

            if (transfer.Status == TransferStatus.Held)
                await EvaluateFraudAsync(transfer, item, cancellationToken);
        }
        catch (TransferConcurrencyException)
        {
            logger.LogWarning("Transfer {TransferId} changed concurrently; processing will not be retried automatically", transfer.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unexpected processing failure for transfer {TransferId}", transfer.Id);
        }
    }

    private async Task PlaceHoldAsync(Transfer transfer, TransferWorkItem item, CancellationToken cancellationToken)
    {
        Guid walletId;
        try
        {
            walletId = await RetryAsync(() => wallets.GetSourceWalletIdAsync(item.AccessToken, item.CorrelationId, cancellationToken), cancellationToken);
        }
        catch (WalletOperationException exception) when (exception.StatusCode == 404)
        {
            await FailAsync(transfer, "SourceWalletNotFound", "У отправителя нет RUB-кошелька.", item.CorrelationId, cancellationToken);
            return;
        }
        catch (Exception exception) when (IsTransient(exception))
        {
            logger.LogWarning(exception, "Source wallet lookup failed for transfer {TransferId}; transfer remains Created", transfer.Id);
            return;
        }

        try
        {
            var hold = await RetryAsync(
                () => wallets.PlaceHoldAsync(walletId, transfer, item.AccessToken, item.CorrelationId, cancellationToken),
                cancellationToken);
            var fromStatus = transfer.Status;
            transfer.MarkHeld(hold.HoldId, hold.WalletId, item.CorrelationId);
            await SaveTransferAsync(transfer, fromStatus, item.CorrelationId, cancellationToken);
        }
        catch (WalletOperationException exception) when (exception.StatusCode is 404 or 403 or 401 or 409)
        {
            var code = exception.StatusCode switch
            {
                404 => "SourceWalletNotFound",
                403 or 401 => "WalletAccessDenied",
                _ => "WalletHoldRejected"
            };
            await FailAsync(transfer, code, exception.Message, item.CorrelationId, cancellationToken);
        }
        catch (Exception exception) when (IsTransient(exception))
        {
            logger.LogWarning(exception, "Hold outcome is unknown for transfer {TransferId}; transfer remains Created", transfer.Id);
        }
    }

    private async Task EvaluateFraudAsync(Transfer transfer, TransferWorkItem item, CancellationToken cancellationToken)
    {
        FraudDecision decision;
        string blockCode = "FraudBlocked";
        try
        {
            decision = await fraud.CheckAsync(transfer, item.AccessToken, item.CorrelationId, cancellationToken);
        }
        catch (FraudUnavailableException exception)
        {
            logger.LogWarning(exception, "Fraud unavailable for transfer {TransferId}; using fallback", transfer.Id);
            decimal threshold = 0m;
            try
            {
                threshold = await fraud.GetFallbackThresholdAsync(cancellationToken) ?? 0m;
            }
            catch (Exception fallbackException) when (fallbackException is not OperationCanceledException)
            {
                logger.LogWarning(fallbackException, "Fraud fallback settings unavailable for transfer {TransferId}", transfer.Id);
            }

            decision = transfer.Amount < threshold ? FraudDecision.Approve : FraudDecision.Block;
            blockCode = "FallbackBlocked";
        }

        if (decision == FraudDecision.Approve)
            await ConfirmAsync(transfer, item, cancellationToken);
        else
            await ReleaseAsync(transfer, item, blockCode, cancellationToken);
    }

    private async Task ConfirmAsync(Transfer transfer, TransferWorkItem item, CancellationToken cancellationToken)
    {
        try
        {
            await RetryActionAsync(() => wallets.ConfirmHoldAsync(transfer.HoldId!.Value, item.AccessToken, item.CorrelationId, cancellationToken), cancellationToken);
            var fromStatus = transfer.Status;
            transfer.Complete(item.CorrelationId);
            await SaveTransferAsync(transfer, fromStatus, item.CorrelationId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Confirm outcome is unknown for transfer {TransferId}", transfer.Id);
            var fromStatus = transfer.Status;
            transfer.MarkConfirming();
            await SaveTransferAsync(transfer, fromStatus, item.CorrelationId, cancellationToken);
        }
    }

    private async Task ReleaseAsync(Transfer transfer, TransferWorkItem item, string code, CancellationToken cancellationToken)
    {
        try
        {
            await RetryActionAsync(() => wallets.ReleaseHoldAsync(transfer.HoldId!.Value, item.AccessToken, item.CorrelationId, cancellationToken), cancellationToken);
        }
        catch (WalletOperationException exception) when (exception.StatusCode == 409)
        {
            logger.LogWarning(exception, "Release returned conflict for transfer {TransferId}; manual reconciliation required", transfer.Id);
            var fromStatus = transfer.Status;
            transfer.MarkConfirming();
            await SaveTransferAsync(transfer, fromStatus, item.CorrelationId, cancellationToken);
            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Release failed for transfer {TransferId}; hold may require manual cleanup", transfer.Id);
            await FailAsync(transfer, "HoldReleaseFailed", "Не удалось освободить холд; требуется проверка.", item.CorrelationId, cancellationToken);
            return;
        }

        await FailAsync(transfer, code, "Перевод заблокирован проверкой безопасности.", item.CorrelationId, cancellationToken);
    }

    private async Task FailAsync(Transfer transfer, string code, string message, Guid correlationId, CancellationToken cancellationToken)
    {
        var fromStatus = transfer.Status;
        transfer.Fail(code, message, correlationId);
        await SaveTransferAsync(transfer, fromStatus, correlationId, cancellationToken);
    }

    private async Task SaveTransferAsync(Transfer transfer, TransferStatus fromStatus, Guid correlationId, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in transfer.Events)
            await outbox.AddAsync(OutboxMessage.Create(domainEvent), cancellationToken);

        await audit.AddAsync(TransferAuditEntry.Create(transfer, fromStatus, correlationId), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        transfer.ClearEvents();
    }

    private static async Task RetryActionAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                await action();
                return;
            }
            catch (Exception exception) when (attempt < 2 && IsTransient(exception) && !cancellationToken.IsCancellationRequested)
            {
                last = exception;
            }
        }

        throw last ?? new InvalidOperationException("Retry loop completed without a result.");
    }

    private static async Task<T> RetryAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                return await action();
            }
            catch (Exception exception) when (attempt < 2 && IsTransient(exception) && !cancellationToken.IsCancellationRequested)
            {
                last = exception;
            }
        }

        throw last ?? new InvalidOperationException("Retry loop completed without a result.");
    }

    private static bool IsTransient(Exception exception) => exception switch
    {
        WalletOperationException wallet => wallet.StatusCode >= 500 || wallet.StatusCode == 429,
        HttpRequestException => true,
        TaskCanceledException => true,
        _ => false
    };
}
