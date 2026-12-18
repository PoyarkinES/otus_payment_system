// Заглушка сервиса Fraud для локального стенда и демо-стека:
// блокирует переводы от BlockThreshold и отдаёт порог для fallback-режима Payments.
const decimal BlockThreshold = 900m;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/fraud/check", (FraudCheckRequest request) =>
    Results.Ok(new FraudDecisionResponse(request.Amount >= BlockThreshold ? "Block" : "Approve")));

app.MapGet("/fraud/settings", () => Results.Ok(new FraudSettingsResponse(BlockThreshold)));

app.Run();

internal sealed record FraudCheckRequest(
    Guid TransferId,
    Guid FromUserId,
    Guid ToUserId,
    decimal Amount,
    string? Currency);

internal sealed record FraudDecisionResponse(string Decision);

internal sealed record FraudSettingsResponse(decimal FallbackThreshold);
