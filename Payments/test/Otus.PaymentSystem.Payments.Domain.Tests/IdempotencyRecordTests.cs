using Otus.PaymentSystem.Payments.Domain.Aggregates;
using Otus.PaymentSystem.Payments.Domain.Exceptions;

namespace Otus.PaymentSystem.Payments.Domain.Tests;

public class IdempotencyRecordTests
{
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Start_SetsInProgressAndTtl()
    {
        var record = IdempotencyRecord.Start(User, "key-1", "hash", Now);

        Assert.Equal(IdempotencyState.InProgress, record.State);
        Assert.Equal(Now.AddHours(24), record.ExpiresAt);
    }

    [Fact]
    public void Start_EmptyKey_Throws()
    {
        Assert.Throws<ArgumentException>(() => IdempotencyRecord.Start(User, " ", "hash", Now));
    }

    [Fact]
    public void CompleteAccepted_StoresStatusAndResponse()
    {
        var record = IdempotencyRecord.Start(User, "key-1", "hash", Now);
        var transferId = Guid.NewGuid();

        record.CompleteAccepted(transferId, "{\"status\":\"Created\"}", Now);

        Assert.Equal(IdempotencyState.Completed, record.State);
        Assert.Equal(202, record.HttpStatus);
        Assert.Equal(transferId, record.TransferId);
        Assert.Equal("{\"status\":\"Created\"}", record.ResponseBody);
    }

    [Fact]
    public void CompleteFailure_StoresErrorCode()
    {
        var record = IdempotencyRecord.Start(User, "key-1", "hash", Now);

        record.CompleteFailure(404, "RecipientNotFound", "{\"detail\":\"nope\"}", Now);

        Assert.Equal(IdempotencyState.Completed, record.State);
        Assert.Equal(404, record.HttpStatus);
        Assert.Equal("RecipientNotFound", record.ErrorCode);
    }

    [Fact]
    public void CompleteFailure_NonErrorStatus_Throws()
    {
        var record = IdempotencyRecord.Start(User, "key-1", "hash", Now);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => record.CompleteFailure(202, "x", "{}", Now));
    }

    [Fact]
    public void CompleteTwice_Throws()
    {
        var record = IdempotencyRecord.Start(User, "key-1", "hash", Now);
        record.CompleteAccepted(Guid.NewGuid(), "{}", Now);

        Assert.Throws<InvalidOperationException>(
            () => record.CompleteAccepted(Guid.NewGuid(), "{}", Now));
    }
}
