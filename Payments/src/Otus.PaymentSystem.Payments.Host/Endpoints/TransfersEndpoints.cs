using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Otus.PaymentSystem.AspNetCore;
using Otus.PaymentSystem.AspNetCore.Problems;
using Otus.PaymentSystem.Payments.Application.Commands.CreateTransfer;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Queries.GetTransfer;
using Otus.PaymentSystem.Payments.Application.Queries.GetTransfers;
using Otus.PaymentSystem.Payments.Host.Contracts;

namespace Otus.PaymentSystem.Payments.Host.Endpoints;

public static class TransfersEndpoints
{
    public static IEndpointRouteBuilder MapTransfersEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/transfers")
            .WithTags("Transfers")
            .RequireAuthorization();

        group.MapPost("", Create)
            .WithName("CreateTransfer")
            .Produces(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("", List)
            .WithName("ListTransfers")
            .Produces<IReadOnlyCollection<TransferDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/{id:guid}", Get)
            .WithName("GetTransfer")
            .Produces<TransferDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> Create(
        HttpContext context,
        CreateTransferRequest request,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        ClaimsPrincipal user,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        Guid? userId = GetUserId(user);
        if (userId is null)
            return ApiProblems.Result(StatusCodes.Status401Unauthorized);

        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200)
            return ApiProblems.Result(StatusCodes.Status400BadRequest, "Заголовок Idempotency-Key обязателен (1..200 символов).");

        var authorization = context.Request.Headers.Authorization;
        var accessToken = authorization == StringValues.Empty ? string.Empty : authorization.ToString().Replace("Bearer ", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(accessToken))
            return ApiProblems.Result(StatusCodes.Status401Unauthorized);

        var correlationHeader = CorrelationIdHeader.Get(context);
        var correlationId = Guid.TryParse(correlationHeader, out var parsed) ? parsed : Guid.NewGuid();

        var command = new CreateTransferCommand(
            userId.Value,
            request.ToUserId,
            request.Amount,
            request.Currency,
            idempotencyKey,
            accessToken,
            correlationId);

        CreateTransferResult result = await mediator.Send(command, cancellationToken);
        return Results.Text(result.Body, ApiProblems.ContentType, System.Text.Encoding.UTF8, result.HttpStatus);
    }

    private static async Task<IResult> List(
        ClaimsPrincipal user,
        IMediator mediator,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        Guid? userId = GetUserId(user);
        if (userId is null)
            return ApiProblems.Result(StatusCodes.Status401Unauthorized);

        IReadOnlyCollection<TransferDto> result = await mediator.Send(
            new GetTransfersQuery(userId.Value, Math.Clamp(limit ?? 20, 1, 100)),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> Get(
        Guid id,
        ClaimsPrincipal user,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        Guid? userId = GetUserId(user);
        if (userId is null)
            return ApiProblems.Result(StatusCodes.Status401Unauthorized);

        TransferDto result = await mediator.Send(new GetTransferQuery(id, userId.Value), cancellationToken);
        return Results.Ok(result);
    }

    private static Guid? GetUserId(ClaimsPrincipal user)
    {
        var sub = user.FindFirst("sub")?.Value;
        return Guid.TryParse(sub, out var id) ? id : null;
    }
}
