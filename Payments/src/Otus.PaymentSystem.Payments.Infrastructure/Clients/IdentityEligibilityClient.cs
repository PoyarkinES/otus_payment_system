using System.Net;
using System.Net.Http.Json;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;
using Otus.PaymentSystem.Payments.Application.Exceptions;

namespace Otus.PaymentSystem.Payments.Infrastructure.Clients;

public sealed class IdentityEligibilityClient(HttpClient http) : IUserEligibilityClient
{
    public async Task<UserEligibilityResult> CheckAsync(Guid userId, string accessToken, Guid correlationId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"internal/users/{userId}/eligibility");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("X-Correlation-Id", correlationId.ToString());

        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new UserEligibilityResult(false, false, null);
            if (!response.IsSuccessStatusCode)
                throw new UserEligibilityUnavailableException($"Identity eligibility returned {(int)response.StatusCode}.");

            var result = await response.Content.ReadFromJsonAsync<EligibilityResponse>(ct);
            return result is null
                ? throw new UserEligibilityUnavailableException("Identity returned an empty eligibility response.")
                : new UserEligibilityResult(result.Exists, result.Eligible, result.Status);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UserEligibilityUnavailableException("Identity eligibility request timed out.");
        }
        catch (HttpRequestException exception)
        {
            throw new UserEligibilityUnavailableException("Identity eligibility request failed.", exception);
        }
    }

    private sealed record EligibilityResponse(bool Exists, bool Eligible, string? Status);
}
