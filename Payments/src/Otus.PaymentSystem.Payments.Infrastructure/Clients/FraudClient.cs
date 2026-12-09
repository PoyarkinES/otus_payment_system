using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;
using Otus.PaymentSystem.Payments.Domain.Aggregates;

namespace Otus.PaymentSystem.Payments.Infrastructure.Clients;

public sealed class FraudClient(IHttpClientFactory httpClientFactory, TimeProvider timeProvider) : IFraudClient, IDisposable
{
    private static readonly TimeSpan SettingsTtl = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _settingsLock = new(1, 1);
    private decimal? _threshold;
    private DateTimeOffset _settingsExpiresAt;

    public void Dispose() => _settingsLock.Dispose();

    public async Task<FraudDecision> CheckAsync(Transfer transfer, string accessToken, Guid correlationId, CancellationToken ct = default)
    {
        var client = httpClientFactory.CreateClient("fraud");
        using var request = new HttpRequestMessage(HttpMethod.Post, "fraud/check")
        {
            Content = JsonContent.Create(new
            {
                transferId = transfer.Id,
                fromUserId = transfer.FromUserId,
                toUserId = transfer.ToUserId,
                amount = transfer.Amount,
                currency = transfer.Currency
            })
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("X-Correlation-Id", correlationId.ToString());

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new FraudUnavailableException($"Fraud check returned {(int)response.StatusCode}.");

            var result = await response.Content.ReadFromJsonAsync<DecisionResponse>(ct);
            var value = result?.Decision;
            if (string.Equals(value, "Approve", StringComparison.OrdinalIgnoreCase) || value == "0")
                return FraudDecision.Approve;
            if (string.Equals(value, "Block", StringComparison.OrdinalIgnoreCase) || value == "1")
                return FraudDecision.Block;

            throw new FraudUnavailableException("Fraud returned an unknown decision.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FraudUnavailableException("Fraud check timed out.");
        }
        catch (HttpRequestException exception)
        {
            throw new FraudUnavailableException("Fraud check failed.", exception);
        }
    }

    public async Task<decimal?> GetFallbackThresholdAsync(CancellationToken ct = default)
    {
        if (_threshold.HasValue && _settingsExpiresAt > timeProvider.GetUtcNow())
            return _threshold;

        await _settingsLock.WaitAsync(ct);
        try
        {
            if (_threshold.HasValue && _settingsExpiresAt > timeProvider.GetUtcNow())
                return _threshold;

            var client = httpClientFactory.CreateClient("fraud");
            using var response = await client.GetAsync("fraud/settings", ct);
            if (!response.IsSuccessStatusCode)
                throw new FraudUnavailableException($"Fraud settings returned {(int)response.StatusCode}.");

            var settings = await response.Content.ReadFromJsonAsync<SettingsResponse>(ct)
                ?? throw new FraudUnavailableException("Fraud settings response was empty.");
            _threshold = settings.FallbackThreshold;
            _settingsExpiresAt = timeProvider.GetUtcNow().Add(SettingsTtl);
            return _threshold;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FraudUnavailableException("Fraud settings request timed out.");
        }
        catch (HttpRequestException exception)
        {
            throw new FraudUnavailableException("Fraud settings request failed.", exception);
        }
        finally
        {
            _settingsLock.Release();
        }
    }

    private sealed record DecisionResponse(string? Decision);
    private sealed record SettingsResponse(decimal FallbackThreshold);
}
