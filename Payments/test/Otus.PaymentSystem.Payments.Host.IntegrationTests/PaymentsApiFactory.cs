using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Host.IntegrationTests.Fakes;
using Otus.PaymentSystem.Payments.Infrastructure.Clients;

namespace Otus.PaymentSystem.Payments.Host.IntegrationTests;

public sealed class PaymentsApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;

    public PaymentsApiFactory()
    {
        _connectionString = Environment.GetEnvironmentVariable("PAYMENTS_API_TEST_DB")
            ?? throw new InvalidOperationException(
                "Задайте PAYMENTS_API_TEST_DB (Host=localhost;Port=5434;Database=otus_payments_api_test;Username=postgres;Password=...).");
    }

    public FakeIdentityEligibilityHandler Identity { get; } = new();

    public FakeWalletsHandler Wallets { get; } = new();

    public FakeFraudHandler Fraud { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.UseSetting("ConnectionStrings:PaymentsDb", _connectionString);
        builder.UseSetting("Database:AutoMigrate", "true");
        builder.UseSetting("Jwt:Issuer", "test");
        builder.UseSetting("Jwt:Audience", "test");
        builder.UseSetting("Jwt:JwksUri", "http://localhost/unused");
        builder.UseSetting("Swagger:Enabled", "false");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("Services:Identity", "http://identity.test/");
        builder.UseSetting("Services:Wallets", "http://wallets.test/");
        builder.UseSetting("Services:Fraud", "http://fraud.test/");
        builder.UseSetting("Redis:ConnectionString", "");

        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

            services.AddHttpClient<IUserEligibilityClient, IdentityEligibilityClient>()
                .ConfigurePrimaryHttpMessageHandler(() => Identity);
            services.AddHttpClient<IWalletsClient, WalletsClient>()
                .ConfigurePrimaryHttpMessageHandler(() => Wallets);
            services.AddHttpClient("fraud")
                .ConfigurePrimaryHttpMessageHandler(() => Fraud);
        });
    }

    public HttpClient CreateClientFor(Guid userId)
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-UserId", userId.ToString());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return client;
    }
}
