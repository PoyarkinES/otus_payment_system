using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Infrastructure.Messaging;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence.OutboxHandling;

public sealed class EfOutboxBatchStore(
    PaymentsDbContext dbContext,
    ILogger<EfOutboxBatchStore> logger) : IOutboxBatchStore
{
    private const int BatchSize = 50;
    private const string PendingOutboxSql = """
                                            SELECT * FROM "Outbox"
                                            WHERE "PublishedAt" IS NULL
                                                AND "NextAttemptAt" <= now()
                                            ORDER BY "OccurredAt"
                                            LIMIT {0}
                                            FOR UPDATE SKIP LOCKED
                                            """;

    public async Task<int> PublishPendingAsync(
        Func<OutboxMessage, CancellationToken, Task> publishMessageAsync,
        CancellationToken cancellationToken)
    {
        List<OutboxMessage> batch;
        await using (IDbContextTransaction transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                batch = await dbContext.Outbox
                    .FromSqlRaw(PendingOutboxSql, BatchSize)
                    .ToListAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (Exception rollbackException)
                {
                    logger.LogError(rollbackException, "Failed to roll back the outbox selection transaction.");
                }

                throw;
            }
        }

        var publishedCount = 0;

        foreach (OutboxMessage message in batch)
        {
            try
            {
                await publishMessageAsync(message, cancellationToken);
                message.MarkPublished(DateTimeOffset.UtcNow);
                publishedCount++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Failed to publish outbox message {MessageId}",
                    message.Id);

                var delaySeconds = message.Attempts switch
                {
                    0 => 1,
                    1 => 2,
                    2 => 4,
                    3 => 8,
                    4 => 16,
                    _ => 30
                };

                message.MarkAttempt(DateTimeOffset.UtcNow.AddSeconds(delaySeconds));
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return publishedCount;
    }
}
