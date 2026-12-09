namespace Otus.PaymentSystem.Payments.Domain.Aggregates;

public sealed class IdempotencyRecord
{
    public Guid FromUserId { get; private set; }
    public string Key { get; private set; } = null!;
    public string RequestHash { get; private set; } = null!;
    public IdempotencyState State { get; private set; }
    public Guid? TransferId { get; private set; }
    public int HttpStatus { get; private set; }
    public string? ResponseBody { get; private set; }
    public string? ErrorCode { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }

    private IdempotencyRecord()
    {
    }

    private IdempotencyRecord(Guid fromUserId, string key, string requestHash, DateTimeOffset now)
    {
        FromUserId = fromUserId;
        Key = key;
        RequestHash = requestHash;
        State = IdempotencyState.InProgress;
        CreatedAt = now;
        UpdatedAt = now;
        ExpiresAt = now.AddHours(24);
    }

    public static IdempotencyRecord Start(Guid fromUserId, string key, string requestHash, DateTimeOffset now)
    {
        if (fromUserId == Guid.Empty)
            throw new ArgumentException("UserId is required.", nameof(fromUserId));
        if (string.IsNullOrWhiteSpace(key) || key.Length > 200)
            throw new ArgumentException("Idempotency key must be 1..200 characters.", nameof(key));
        if (string.IsNullOrWhiteSpace(requestHash))
            throw new ArgumentException("Request hash is required.", nameof(requestHash));

        return new IdempotencyRecord(fromUserId, key, requestHash, now);
    }

    public void CompleteAccepted(Guid transferId, string responseBody, DateTimeOffset now)
    {
        if (State != IdempotencyState.InProgress)
            throw new InvalidOperationException("Idempotency record is already completed.");

        State = IdempotencyState.Completed;
        TransferId = transferId;
        HttpStatus = 202;
        ResponseBody = responseBody;
        ErrorCode = null;
        UpdatedAt = now;
        ExpiresAt = now.AddHours(24);
    }

    public void CompleteFailure(int status, string errorCode, string responseBody, DateTimeOffset now)
    {
        if (State != IdempotencyState.InProgress)
            throw new InvalidOperationException("Idempotency record is already completed.");
        if (status is < 400 or >= 600)
            throw new ArgumentOutOfRangeException(nameof(status));

        State = IdempotencyState.Completed;
        HttpStatus = status;
        ResponseBody = responseBody;
        ErrorCode = errorCode;
        UpdatedAt = now;
        ExpiresAt = now.AddHours(24);
    }
}
