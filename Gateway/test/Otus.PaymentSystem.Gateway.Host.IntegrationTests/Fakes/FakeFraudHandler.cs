using System.Net;
using System.Text;

namespace Otus.PaymentSystem.Gateway.Host.IntegrationTests.Fakes;

/// <summary>Поддельный Fraud для сквозного E2E через Gateway: всегда одобряет перевод.</summary>
public sealed class FakeFraudHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath;

        if (request.Method == HttpMethod.Post && path == "/fraud/check")
        {
            await request.Content!.ReadAsStringAsync(cancellationToken);
            return Json(HttpStatusCode.OK, "{\"decision\":\"Approve\"}");
        }

        if (request.Method == HttpMethod.Get && path == "/fraud/settings")
            return Json(HttpStatusCode.OK, "{\"fallbackThreshold\":900}");

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
