namespace Otus.PaymentSystem.Gateway.Host.IntegrationTests;

/// <summary>Направляет HTTP-запросы в нужный TestServer по хосту URI.</summary>
public sealed class RoutingHttpMessageHandler : HttpMessageHandler
{
    private readonly Dictionary<string, HttpMessageInvoker> _invokers;

    public RoutingHttpMessageHandler(IReadOnlyDictionary<string, HttpMessageHandler> handlers)
    {
        _invokers = handlers.ToDictionary(pair => pair.Key, pair => new HttpMessageInvoker(pair.Value, disposeHandler: false));
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string host = request.RequestUri!.Host;
        if (!_invokers.TryGetValue(host, out HttpMessageInvoker? invoker))
            throw new InvalidOperationException($"Не найден тестовый обработчик для хоста '{host}'.");

        return invoker.SendAsync(request, cancellationToken);
    }
}
