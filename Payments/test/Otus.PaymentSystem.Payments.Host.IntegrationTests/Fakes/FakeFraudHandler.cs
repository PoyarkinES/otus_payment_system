using System.Net;
using System.Text;

namespace Otus.PaymentSystem.Payments.Host.IntegrationTests.Fakes;

public enum FraudMode
{
    Approve,
    Block,
    Unavailable
}

/// <summary>Поддельный Fraud по контракту заглушки FraudStub: check/settings.</summary>
public sealed class FakeFraudHandler : HttpMessageHandler
{
    private int _checkCalls;
    private int _settingsCalls;

    public FraudMode Mode { get; set; } = FraudMode.Approve;

    public bool SettingsUnavailable { get; set; }

    public decimal FallbackThreshold { get; set; } = 900m;

    public int CheckCalls => Volatile.Read(ref _checkCalls);

    public int SettingsCalls => Volatile.Read(ref _settingsCalls);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath;

        if (request.Method == HttpMethod.Post && path == "/fraud/check")
        {
            Interlocked.Increment(ref _checkCalls);
            await request.Content!.ReadAsStringAsync(cancellationToken);
            if (Mode == FraudMode.Unavailable)
                return Problem(HttpStatusCode.ServiceUnavailable, "FraudUnavailable", "Fraud is unavailable.");

            string decision = Mode == FraudMode.Block ? "Block" : "Approve";
            return Json(HttpStatusCode.OK, $"{{\"decision\":\"{decision}\"}}");
        }

        if (request.Method == HttpMethod.Get && path == "/fraud/settings")
        {
            Interlocked.Increment(ref _settingsCalls);
            if (SettingsUnavailable)
                return Problem(HttpStatusCode.ServiceUnavailable, "FraudUnavailable", "Fraud is unavailable.");

            return Json(HttpStatusCode.OK, $"{{\"fallbackThreshold\":{FallbackThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}");
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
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
