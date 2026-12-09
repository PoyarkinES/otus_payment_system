using Otus.PaymentSystem.Identity.Application.Interfaces;
using Otus.PaymentSystem.Identity.Domain.Aggregates;
using Otus.PaymentSystem.Identity.Domain.ValueObjects;

namespace Otus.PaymentSystem.Identity.Host.Endpoints;

/// <summary>
/// Внутренний контракт для сервисов (сейчас — Payments): проверка того, что
/// пользователь существует и активен, без раскрытия PII. Защищён обычным JWT
/// (сервисной аутентификации в MVP нет), профиль при этом не раскрывается.
/// </summary>
public static class EligibilityEndpoints
{
    public static IEndpointRouteBuilder MapEligibilityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/internal/users/{id:guid}/eligibility", GetEligibility)
            .WithName("GetUserEligibility")
            .RequireAuthorization()
            .Produces<UserEligibilityResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }

    private static async Task<IResult> GetEligibility(Guid id, IUserRepository users, CancellationToken ct)
    {
        User? user = await users.GetByIdAsync(id, ct);
        if (user is null)
            return Results.Ok(new UserEligibilityResponse(false, false, null));

        var eligible = user.Status == UserStatus.Active;
        return Results.Ok(new UserEligibilityResponse(true, eligible, user.Status.ToString()));
    }

    public sealed record UserEligibilityResponse(bool Exists, bool Eligible, string? Status);
}
