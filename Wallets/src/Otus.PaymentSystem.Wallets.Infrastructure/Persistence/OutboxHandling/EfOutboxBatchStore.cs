using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.Wallets.Domain.Aggregates;
using Otus.PaymentSystem.Wallets.Infrastructure.Messaging;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Persistence.OutboxHandling;

public sealed class EfOutboxBatchStore(
    WalletsDbContext dbContext,
    ILogger<EfOutboxBatchStore> logger) : IOutboxBatchStore
{
    private const int BatchSize = 50;
    private const string PendingOutboxSql = """
        SELECT * FROM "Outbox"
        WHERE "PublishedAt" IS NULL
        ORDER BY "OccurredAt"
        LIMIT {0}
        FOR UPDATE SKIP LOCKED
        """;

    public async Task<int> PublishPendingAsync(
        Func<Outbox, CancellationToken, Task> publishMessageAsync,
        CancellationToken cancellationToken)
    {
        List<Outbox> batch;
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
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

        foreach (Outbox message in batch)
        {
            await publishMessageAsync(message, cancellationToken);
        }

        if (batch.Count > 0)
        {
            Guid[] messageIds = batch.Select(message => message.Id).ToArray();
            await dbContext.Database.ExecuteSqlRawAsync(
                "UPDATE \"Outbox\" SET \"PublishedAt\" = now() WHERE \"Id\" = ANY ({0})",
                new object[] { messageIds },
                cancellationToken);
        }

        return batch.Count;
    }
}