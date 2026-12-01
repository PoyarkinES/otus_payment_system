using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Gateway.Host.Endpoints;
using Otus.PaymentSystem.Gateway.Host.Middleware;

namespace Otus.PaymentSystem.Gateway.Host.Tests;

public sealed class BffTransfersEndpointTests
{
    private static readonly Guid UserId = Guid.Parse("78caacac-28fb-43e9-99c5-67cbaf3560bb");
    private static readonly Guid TransferId = Guid.Parse("d53a9d52-0f06-4677-8e2b-8f6a09b2a1f1");
    private const string Authorization = "Bearer access-token";
    private const string CorrelationId = "bff-correlation-1";

    [Fact]
    public async Task GetTransfersAsync_ReturnsTransfers_AndForwardsHeaders()
    {
        var handler = new PaymentsHandler(_ => Json(HttpStatusCode.OK, new[]
        {
            TransferDto(TransferId, "Completed")
        }));
        var context = CreateContext();

        (int status, string body) = await CallEndpointAsync(context, handler, limit: null);

        Assert.Equal(StatusCodes.Status200OK, status);
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement transfer = Assert.Single(document.RootElement.GetProperty("transfers").EnumerateArray());
        Assert.Equal(TransferId, transfer.GetProperty("id").GetGuid());
        Assert.Equal(UserId, transfer.GetProperty("fromUserId").GetGuid());
        Assert.Equal("Completed", transfer.GetProperty("status").GetString());
        Assert.Equal(100m, transfer.GetProperty("amount").GetDecimal());
        Assert.Equal("RUB", transfer.GetProperty("currency").GetString());

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/transfers?limit=20", request.Path);
        Assert.Equal(Authorization, request.Authorization);
        Assert.Equal(CorrelationId, request.CorrelationId);
    }

    [Fact]
    public async Task GetTransfersAsync_CustomLimit_IsForwarded()
    {
        var handler = new PaymentsHandler(_ => Json(HttpStatusCode.OK, Array.Empty<PaymentTransferDto>()));

        (int status, string body) = await CallEndpointAsync(CreateContext(), handler, limit: 5);

        Assert.Equal(StatusCodes.Status200OK, status);
        using JsonDocument document = JsonDocument.Parse(body);
        Assert.Empty(document.RootElement.GetProperty("transfers").EnumerateArray());
        Assert.Equal("/transfers?limit=5", Assert.Single(handler.Requests).Path);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task GetTransfersAsync_InvalidLimit_Returns400WithoutCallingPayments(int value)
    {
        var handler = new PaymentsHandler(_ => throw new InvalidOperationException("Payments must not be called."));

        (int status, _) = await CallEndpointAsync(CreateContext(), handler, value);

        Assert.Equal(StatusCodes.Status400BadRequest, status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetTransfersAsync_NoSubClaim_Returns401WithoutCallingPayments()
    {
        var handler = new PaymentsHandler(_ => throw new InvalidOperationException("Payments must not be called."));
        var context = new DefaultHttpContext();

        (int status, _) = await CallEndpointAsync(context, handler, limit: null);

        Assert.Equal(StatusCodes.Status401Unauthorized, status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetTransfersAsync_UpstreamError_Returns502()
    {
        var handler = new PaymentsHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        (int status, _) = await CallEndpointAsync(CreateContext(), handler, limit: null);

        Assert.Equal(StatusCodes.Status502BadGateway, status);
    }

    [Fact]
    public async Task GetTransfersAsync_UpstreamUnavailable_Returns503()
    {
        var handler = new PaymentsHandler(_ => throw new HttpRequestException("connection refused"));

        (int status, _) = await CallEndpointAsync(CreateContext(), handler, limit: null);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, status);
    }

    [Fact]
    public async Task GetTransfersAsync_UpstreamTimeout_Returns503()
    {
        var handler = new PaymentsHandler(_ => throw new TaskCanceledException("request timed out"));

        (int status, _) = await CallEndpointAsync(CreateContext(), handler, limit: null);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, status);
    }

    [Fact]
    public async Task GetTransfersAsync_MalformedBody_Returns502()
    {
        var handler = new PaymentsHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("not json", System.Text.Encoding.UTF8, "application/json")
        });

        (int status, _) = await CallEndpointAsync(CreateContext(), handler, limit: null);

        Assert.Equal(StatusCodes.Status502BadGateway, status);
    }

    private static async Task<(int Status, string Body)> CallEndpointAsync(
        HttpContext context,
        PaymentsHandler handler,
        int? limit)
    {
        IResult result = await BffEndpoints.GetTransfersAsync(
            limit,
            context,
            new StubHttpClientFactory(handler),
            NullLoggerFactory.Instance,
            CancellationToken.None);

        var resultContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddOptions().AddLogging().BuildServiceProvider()
        };
        resultContext.Response.Body = new MemoryStream();
        await result.ExecuteAsync(resultContext);
        resultContext.Response.Body.Position = 0;
        using var reader = new StreamReader(resultContext.Response.Body);
        return (resultContext.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private static DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", UserId.ToString("D"))], "Test"));
        context.Request.Headers.Authorization = Authorization;
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = CorrelationId;
        return context;
    }

    private static PaymentTransferDto TransferDto(Guid id, string status) =>
        new(id, UserId, Guid.NewGuid(), null, null, 100m, "RUB", status, null, null,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null);

    private static HttpResponseMessage Json(HttpStatusCode status, object value) =>
        new(status) { Content = JsonContent.Create(value) };

    private sealed record PaymentTransferDto(
        Guid Id,
        Guid FromUserId,
        Guid ToUserId,
        Guid? SourceWalletId,
        Guid? HoldId,
        decimal Amount,
        string Currency,
        string Status,
        string? FailureCode,
        string? FailureMessage,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        DateTimeOffset? CompletedAt);

    private sealed record RequestSnapshot(string Path, string? Authorization, string? CorrelationId);

    private sealed class PaymentsHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public ConcurrentBag<RequestSnapshot> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            request.Headers.TryGetValues(CorrelationIdMiddleware.HeaderName, out IEnumerable<string>? correlationId);
            Requests.Add(new RequestSnapshot(
                request.RequestUri!.PathAndQuery,
                request.Headers.Authorization?.ToString(),
                correlationId?.SingleOrDefault()));
            return Task.FromResult(respond(request));
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal(BffEndpoints.PaymentsClientName, name);
            return new HttpClient(handler, disposeHandler: false)
            {
                BaseAddress = new Uri("http://payments.test/")
            };
        }
    }
}
