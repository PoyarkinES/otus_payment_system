using Microsoft.EntityFrameworkCore;
using Npgsql;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Exceptions;

namespace Otus.PaymentSystem.Payments.Infrastructure.Persistence;

public sealed class PaymentsUnitOfWork(PaymentsDbContext db) : IPaymentsUnitOfWork
{
    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new TransferConcurrencyException("Transfer was modified concurrently.", exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: "23505" } postgres
                                                   && postgres.ConstraintName == "PK_IdempotencyKeys")
        {
            throw new IdempotencyConflictException("Idempotency key was reserved concurrently.", exception);
        }
    }
}
