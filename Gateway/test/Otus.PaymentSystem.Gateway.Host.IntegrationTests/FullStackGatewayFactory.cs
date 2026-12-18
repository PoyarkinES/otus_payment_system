extern alias IdentityHost;
extern alias PaymentsHost;
extern alias WalletsHost;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.AspNetCore.Security;
using Otus.PaymentSystem.Gateway.Host.Endpoints;
using Otus.PaymentSystem.Gateway.Host.IntegrationTests.Fakes;
using Yarp.ReverseProxy.Forwarder;
using IdentityProgram = IdentityHost::Program;
using PaymentsProgram = PaymentsHost::Program;
using WalletsProgram = WalletsHost::Program;
using GatewayJwksKeyStore = Otus.PaymentSystem.Gateway.Host.Security.JwksKeyStore;

namespace Otus.PaymentSystem.Gateway.Host.IntegrationTests;

/// <summary>
/// Полный in-process стек за Gateway: Identity (Development, эфемерный RSA-ключ и JWKS),
/// Wallets, Payments и поддельный Fraud. Gateway проверяет настоящие JWT и проксирует
/// запросы в сервисы по именам хостов identity.test / wallets.test / payments.test.
/// </summary>
public sealed class FullStackGatewayFactory : IAsyncLifetime
{
    private readonly string _identityConnectionString;
    private readonly string _walletsConnectionString;
    private readonly string _paymentsConnectionString;

    public FullStackGatewayFactory()
    {
        _identityConnectionString = RequireEnv("IDENTITY_API_TEST_DB");
        _walletsConnectionString = RequireEnv("WALLETS_API_TEST_DB");
        _paymentsConnectionString = RequireEnv("PAYMENTS_API_TEST_DB");
    }

    public string PaymentsConnectionString => _paymentsConnectionString;

    public FakeFraudHandler Fraud { get; } = new();

    public WebApplicationFactory<IdentityProgram> Identity { get; private set; } = null!;

    public WebApplicationFactory<WalletsProgram> Wallets { get; private set; } = null!;

    public WebApplicationFactory<PaymentsProgram> Payments { get; private set; } = null!;

    public WebApplicationFactory<Program> Gateway { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Identity = new WebApplicationFactory<IdentityProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:IdentityDb", _identityConnectionString);
                builder.UseSetting("Database:AutoMigrate", "true");
                builder.UseSetting("Swagger:Enabled", "false");
                builder.UseSetting("Logging:LogLevel:Default", "Warning");
            });
        _ = Identity.Server;
        HttpMessageHandler identityHandler = Identity.Server.CreateHandler();

        Wallets = new WebApplicationFactory<WalletsProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:WalletsDb", _walletsConnectionString);
                builder.UseSetting("Database:AutoMigrate", "true");
                builder.UseSetting("Jwt:Issuer", "otus-payment-system");
                builder.UseSetting("Jwt:Audience", "otus-payment-system-clients");
                builder.UseSetting("Jwt:JwksUri", "http://identity.test/.well-known/jwks.json");
                builder.UseSetting("RabbitMq:Enabled", "false");
                builder.UseSetting("Swagger:Enabled", "false");
                builder.UseSetting("Logging:LogLevel:Default", "Warning");
                builder.ConfigureTestServices(services => ReplaceJwksKeyStore(services, identityHandler));
            });
        _ = Wallets.Server;
        HttpMessageHandler walletsHandler = Wallets.Server.CreateHandler();

        Payments = new WebApplicationFactory<PaymentsProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:PaymentsDb", _paymentsConnectionString);
                builder.UseSetting("Database:AutoMigrate", "true");
                builder.UseSetting("Jwt:Issuer", "otus-payment-system");
                builder.UseSetting("Jwt:Audience", "otus-payment-system-clients");
                builder.UseSetting("Jwt:JwksUri", "http://identity.test/.well-known/jwks.json");
                builder.UseSetting("Swagger:Enabled", "false");
                builder.UseSetting("Logging:LogLevel:Default", "Warning");
                builder.UseSetting("Services:Identity", "http://identity.test/");
                builder.UseSetting("Services:Wallets", "http://wallets.test/");
                builder.UseSetting("Services:Fraud", "http://fraud.test/");
                builder.UseSetting("Redis:ConnectionString", "");
                builder.ConfigureTestServices(services =>
                {
                    ReplaceJwksKeyStore(services, identityHandler);
                    // Типизированные клиенты Payments зарегистрированы под именами интерфейсов:
                    // подменяем их первичные обработчики на TestServer'ы сервисов.
                    services.AddHttpClient("IUserEligibilityClient")
                        .ConfigurePrimaryHttpMessageHandler(() => identityHandler);
                    services.AddHttpClient("IWalletsClient")
                        .ConfigurePrimaryHttpMessageHandler(() => walletsHandler);
                    services.AddHttpClient("fraud")
                        .ConfigurePrimaryHttpMessageHandler(() => Fraud);
                });
            });
        _ = Payments.Server;
        HttpMessageHandler paymentsHandler = Payments.Server.CreateHandler();

        var routingHandler = new RoutingHttpMessageHandler(new Dictionary<string, HttpMessageHandler>
        {
            ["identity.test"] = identityHandler,
            ["wallets.test"] = walletsHandler,
            ["payments.test"] = paymentsHandler
        });

        Gateway = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ReverseProxy:Clusters:identity:Destinations:primary:Address", "http://identity.test:5100/");
                builder.UseSetting("ReverseProxy:Clusters:wallets:Destinations:primary:Address", "http://wallets.test:5200/");
                builder.UseSetting("ReverseProxy:Clusters:payments:Destinations:primary:Address", "http://payments.test:5301/");
                builder.UseSetting("Jwt:JwksUri", "http://identity.test/.well-known/jwks.json");
                builder.UseSetting("Swagger:Enabled", "false");
                builder.UseSetting("Logging:LogLevel:Default", "Warning");
                builder.ConfigureTestServices(services =>
                {
                    ReplaceGatewayJwksKeyStore(services, routingHandler);
                    services.AddSingleton<IForwarderHttpClientFactory>(new TestServerForwarderFactory(routingHandler));
                    services.AddHttpClient(BffEndpoints.IdentityClientName)
                        .ConfigurePrimaryHttpMessageHandler(() => routingHandler);
                    services.AddHttpClient(BffEndpoints.WalletsClientName)
                        .ConfigurePrimaryHttpMessageHandler(() => routingHandler);
                    services.AddHttpClient(BffEndpoints.PaymentsClientName)
                        .ConfigurePrimaryHttpMessageHandler(() => routingHandler);
                });
            });
        _ = Gateway.Server;
    }

    public Task DisposeAsync()
    {
        Gateway?.Dispose();
        Payments?.Dispose();
        Wallets?.Dispose();
        Identity?.Dispose();
        return Task.CompletedTask;
    }

    private static void ReplaceJwksKeyStore(IServiceCollection services, HttpMessageHandler handler)
    {
        services.RemoveAll<JwksKeyStore>();
        services.AddSingleton(serviceProvider => new JwksKeyStore(
            new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(5) },
            "http://identity.test/.well-known/jwks.json",
            serviceProvider.GetRequiredService<ILogger<JwksKeyStore>>()));
    }

    private static void ReplaceGatewayJwksKeyStore(IServiceCollection services, HttpMessageHandler handler)
    {
        services.RemoveAll<GatewayJwksKeyStore>();
        services.AddSingleton(serviceProvider => new GatewayJwksKeyStore(
            new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(5) },
            "http://identity.test/.well-known/jwks.json",
            serviceProvider.GetRequiredService<ILogger<GatewayJwksKeyStore>>()));
    }

    private static string RequireEnv(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException(
            $"Задайте {name} (строка подключения к тестовой БД PostgreSQL для сквозного E2E через Gateway).");
}
