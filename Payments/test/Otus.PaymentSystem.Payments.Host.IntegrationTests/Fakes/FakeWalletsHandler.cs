using System.Net;
using System.Text;
using System.Text.Json;

namespace Otus.PaymentSystem.Payments.Host.IntegrationTests.Fakes;

/// <summary>
/// Поддельный Wallets для Payments: отдаёт один RUB-кошелёк, принимает холды,
/// подтверждения и освобождения. Ошибки включаются свойствами.
/// </summary>
public sealed class FakeWalletsHandler : HttpMessageHandler
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, Guid> _holdIdsByTransfer = new();
    private readonly List<Guid> _confirmedHoldIds = new();
    private readonly List<Guid> _releasedHoldIds = new();
    private int _listCalls;
    private int _placeHoldCalls;
    private int _confirmCalls;
    private int _releaseCalls;
    private int _confirmFailuresRemaining;

    public Guid WalletId { get; } = Guid.NewGuid();

    public int HoldStatusCode { get; set; } = 200;

    public string HoldErrorCode { get; set; } = "InsufficientFunds";

    public int ConfirmStatusCode { get; set; } = 204;

    public string ConfirmErrorCode { get; set; } = "WalletUnavailable";

    public int ReleaseStatusCode { get; set; } = 204;

    public string ReleaseErrorCode { get; set; } = "WalletConflict";

    public int ListCalls { get { lock (_lock) return _listCalls; } }

    public int PlaceHoldCalls { get { lock (_lock) return _placeHoldCalls; } }

    public int ConfirmCalls { get { lock (_lock) return _confirmCalls; } }

    public int ReleaseCalls { get { lock (_lock) return _releaseCalls; } }

    public Guid[] ConfirmHoldIds { get { lock (_lock) return _confirmedHoldIds.ToArray(); } }

    public Guid[] ReleaseHoldIds { get { lock (_lock) return _releasedHoldIds.ToArray(); } }

    public Guid HoldIdFor(Guid transferId)
    {
        lock (_lock)
            return _holdIdsByTransfer[transferId];
    }

    public void FailConfirmTimes(int count)
    {
        lock (_lock)
            _confirmFailuresRemaining = count;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string[] segments = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (request.Method == HttpMethod.Get && segments.Length == 1 && segments[0] == "wallets")
        {
            lock (_lock)
                _listCalls++;
            return Json(HttpStatusCode.OK, $"[{{\"id\":\"{WalletId}\",\"currency\":\"RUB\"}}]");
        }

        if (request.Method == HttpMethod.Post &&
            segments.Length == 3 &&
            segments[0] == "wallets" &&
            segments[2] == "holds" &&
            Guid.TryParse(segments[1], out Guid walletId))
        {
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using JsonDocument document = JsonDocument.Parse(body);
            Guid transferId = document.RootElement.GetProperty("transferId").GetGuid();

            lock (_lock)
            {
                _placeHoldCalls++;
                if (HoldStatusCode != 200)
                    return Problem((HttpStatusCode)HoldStatusCode, HoldErrorCode, "Hold rejected by fake wallets.");

                if (!_holdIdsByTransfer.TryGetValue(transferId, out Guid existingHoldId))
                {
                    existingHoldId = Guid.NewGuid();
                    _holdIdsByTransfer[transferId] = existingHoldId;
                }

                return Json(HttpStatusCode.OK, $"{{\"id\":\"{existingHoldId}\",\"walletId\":\"{walletId}\",\"status\":\"Active\"}}");
            }
        }

        if (request.Method == HttpMethod.Post &&
            segments.Length == 4 &&
            segments[0] == "wallets" &&
            segments[1] == "holds" &&
            Guid.TryParse(segments[2], out Guid holdId))
        {
            if (segments[3] == "confirm")
            {
                lock (_lock)
                {
                    _confirmCalls++;
                    _confirmedHoldIds.Add(holdId);

                    if (_confirmFailuresRemaining > 0)
                    {
                        _confirmFailuresRemaining--;
                        return Problem(HttpStatusCode.ServiceUnavailable, ConfirmErrorCode, "Confirm failed by fake wallets.");
                    }

                    if (ConfirmStatusCode != 204)
                        return Problem((HttpStatusCode)ConfirmStatusCode, ConfirmErrorCode, "Confirm failed by fake wallets.");

                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }
            }

            if (segments[3] == "release")
            {
                lock (_lock)
                {
                    _releaseCalls++;
                    _releasedHoldIds.Add(holdId);

                    if (ReleaseStatusCode != 204)
                        return Problem((HttpStatusCode)ReleaseStatusCode, ReleaseErrorCode, "Release failed by fake wallets.");

                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }
            }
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
