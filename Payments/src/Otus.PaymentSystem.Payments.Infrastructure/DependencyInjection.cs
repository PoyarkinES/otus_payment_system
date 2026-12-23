using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Otus.PaymentSystem.Messaging.RabbitMq;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Infrastructure.Caching;
using Otus.PaymentSystem.Payments.Infrastructure.Clients;
using Otus.PaymentSystem.Payments.Infrastructure.Messaging;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence.OutboxHandling;

namespace Otus.PaymentSystem.Payments.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddPaymentsInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("PaymentsDb")
            ?? throw new InvalidOperationException("ConnectionStrings:PaymentsDb is not configured.");

        services.AddDbContext<PaymentsDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<ITransferRepository, EfTransferRepository>();
        services.AddScoped<IIdempotencyRepository, EfIdempotencyRepository>();
        services.AddScoped<IOutboxRepository, EfOutboxRepository>();
        services.AddScoped<ITransferAuditRepository, EfTransferAuditRepository>();
        services.AddScoped<IPaymentsUnitOfWork, PaymentsUnitOfWork>();
        services.AddScoped<IOutboxBatchStore, EfOutboxBatchStore>();
        services.AddSingleton(TimeProvider.System);

        services.AddHttpClient<IUserEligibilityClient, IdentityEligibilityClient>((sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IConfiguration>()["Services:Identity"] ?? "http://localhost:5100/");
            client.Timeout = TimeSpan.FromSeconds(3);
        });
        services.AddHttpClient<IWalletsClient, WalletsClient>((sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IConfiguration>()["Services:Wallets"] ?? "http://localhost:5200/");
            client.Timeout = TimeSpan.FromSeconds(5);
        });
        services.AddHttpClient("fraud", (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IConfiguration>()["Services:Fraud"] ?? "http://localhost:5300/");
            client.Timeout = TimeSpan.FromSeconds(2);
        });
        services.AddSingleton<IFraudClient, FraudClient>();

        if (string.IsNullOrWhiteSpace(configuration["Redis:ConnectionString"]))
            services.AddSingleton<IUserEligibilityCache, InMemoryUserEligibilityCache>();
        else
            services.AddSingleton<IUserEligibilityCache, RedisUserEligibilityCache>();

        IConfigurationSection rabbitMqSection = configuration.GetSection("RabbitMq");
        if (!bool.TryParse(rabbitMqSection["Enabled"], out var rabbitMqEnabled) || !rabbitMqEnabled) return services;
        var rabbitMqOptions = new RabbitMqOptions(rabbitMqSection["Exchange"] ?? "otus.payments")
        {
            Host = rabbitMqSection["Host"] ?? "localhost",
            Port = int.TryParse(rabbitMqSection["Port"], out var port) ? port : 5672,
            UserName = rabbitMqSection["UserName"] ?? "guest",
            Password = rabbitMqSection["Password"] ?? "guest",
            VirtualHost = rabbitMqSection["VirtualHost"] ?? "/"
        };

        services.AddSingleton(rabbitMqOptions);
        services.AddSingleton<RabbitMqEventPublisher>();
        services.AddSingleton<IIntegrationEventPublisher>(serviceProvider =>
            serviceProvider.GetRequiredService<RabbitMqEventPublisher>());
        services.AddHostedService<RabbitMqEventPublisher>(serviceProvider =>
            serviceProvider.GetRequiredService<RabbitMqEventPublisher>());
        services.AddHostedService<OutboxPublisher>();

        return services;
    }
}
