using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Clients;

public sealed class WalletsClient(HttpClient http) : IWalletsClient
{
    public async Task<Guid> GetSourceWalletIdAsync(string accessToken, Guid correlationId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "wallets");
        AddHeaders(request, accessToken, correlationId);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw await CreateExceptionAsync(response, ct);

        var wallets = await response.Content.ReadFromJsonAsync<List<WalletResponse>>(ct) ?? [];
        var wallet = wallets.FirstOrDefault(item => string.Equals(item.Currency, "RUB", StringComparison.OrdinalIgnoreCase))
            ?? throw new WalletOperationException(404, "SourceWalletNotFound", "У отправителя нет RUB-кошелька.");
        return wallet.Id;
    }

    public async Task<WalletHoldResult> PlaceHoldAsync(Guid walletId, Transfer transfer, string accessToken, Guid correlationId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"wallets/{walletId}/holds")
        {
            Content = JsonContent.Create(new
            {
                transferId = transfer.Id,
                amount = transfer.Amount,
                recipientUserId = transfer.ToUserId
            })
        };
        AddHeaders(request, accessToken, correlationId);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw await CreateExceptionAsync(response, ct);

        var hold = await response.Content.ReadFromJsonAsync<HoldResponse>(ct)
            ?? throw new WalletOperationException(502, "InvalidWalletResponse", "Wallets вернул пустой ответ hold.");
        return new WalletHoldResult(hold.Id, hold.WalletId, hold.Status);
    }

    public async Task ConfirmHoldAsync(Guid holdId, string accessToken, Guid correlationId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"wallets/holds/{holdId}/confirm");
        AddHeaders(request, accessToken, correlationId);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw await CreateExceptionAsync(response, ct);
    }

    public async Task ReleaseHoldAsync(Guid holdId, string accessToken, Guid correlationId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"wallets/holds/{holdId}/release");
        AddHeaders(request, accessToken, correlationId);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw await CreateExceptionAsync(response, ct);
    }

    private static void AddHeaders(HttpRequestMessage request, string accessToken, Guid correlationId)
    {
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("X-Correlation-Id", correlationId.ToString());
    }

    private static async Task<WalletOperationException> CreateExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        string? code = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("code", out var codeElement))
                code = codeElement.GetString();
        }
        catch (JsonException)
        {
        }

        code ??= response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "WalletUnauthorized",
            HttpStatusCode.Forbidden => "WalletForbidden",
            HttpStatusCode.NotFound => "WalletNotFound",
            HttpStatusCode.Conflict => "WalletConflict",
            _ => "WalletUnavailable"
        };

        return new WalletOperationException((int)response.StatusCode, code, $"Wallets вернул {(int)response.StatusCode}.");
    }

    private sealed record WalletResponse(Guid Id, string Currency);
    private sealed record HoldResponse(Guid Id, Guid WalletId, string Status);
}
