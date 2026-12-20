using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Otus.PaymentSystem.Payments.Host.IntegrationTests.Fakes;

public sealed class FakeIdentityEligibilityHandler : HttpMessageHandler
{
    private readonly ConcurrentDictionary<Guid, string> _states = new();
    private readonly ConcurrentDictionary<Guid, int> _calls = new();

    public bool Unavailable { get; set; }

    public void MarkUnknown(Guid userId) => _states[userId] = "missing";

    public void MarkIneligible(Guid userId) => _states[userId] = "blocked";

    public int CallsFor(Guid userId) => _calls.GetValueOrDefault(userId);

    public int TotalCalls => _calls.Values.Sum();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string[] segments = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // GET internal/users/{id}/eligibility
        if (request.Method != HttpMethod.Get ||
            segments.Length != 4 ||
            segments[0] != "internal" ||
            segments[1] != "users" ||
            segments[3] != "eligibility" ||
            !Guid.TryParse(segments[2], out Guid userId))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        _calls.AddOrUpdate(userId, 1, (_, count) => count + 1);

        if (Unavailable)
            return Task.FromResult(Problem(HttpStatusCode.ServiceUnavailable, "IdentityUnavailable", "Identity is unavailable."));

        string json = _states.GetValueOrDefault(userId) switch
        {
            "missing" => "{\"exists\":false,\"eligible\":false,\"status\":null}",
            "blocked" => "{\"exists\":true,\"eligible\":false,\"status\":\"Blocked\"}",
            _ => "{\"exists\":true,\"eligible\":true,\"status\":\"Active\"}"
        };
        return Task.FromResult(Json(HttpStatusCode.OK, json));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string code, string detail) =>
        new(status)
        {
            Content = new StringContent(
                $"{{\"code\":\"{code}\",\"detail\":\"{detail}\"}}",
                Encoding.UTF8,
                "application/problem+json")
        };
}
