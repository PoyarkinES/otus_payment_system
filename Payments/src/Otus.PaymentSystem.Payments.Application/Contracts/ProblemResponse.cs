using System.Text.Json;

namespace Otus.PaymentSystem.Payments.Application.Contracts;

public sealed record ProblemResponse(
    string Type,
    string Title,
    int Status,
    string? Detail,
    Guid TraceId,
    string Code)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static ProblemResponse Create(int status, string code, string detail, Guid traceId) => new(
        $"https://httpstatuses.io/{status}",
        status switch
        {
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            409 => "Conflict",
            503 => "Service Unavailable",
            _ => "Error"
        },
        status,
        detail,
        traceId,
        code);
}
