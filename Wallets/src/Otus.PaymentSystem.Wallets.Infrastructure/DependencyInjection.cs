using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Otus.PaymentSystem.Messaging.RabbitMq;
using Otus.PaymentSystem.Wallets.Application.Interfaces;
using Otus.PaymentSystem.Wallets.Infrastructure.Messaging;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence;
using Otus.PaymentSystem.Wallets.Infrastructure.Persistence.OutboxHandling;

namespace Otus.PaymentSystem.Wallets.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddWalletsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("WalletsDb")
            ?? throw new InvalidOperationException("ConnectionStrings:WalletsDb is not configured.");

        services.AddSingleton<OutboxSaveChangesInterceptor>();

        services.AddDbContext<WalletsDbContext>((serviceProvider, options) =>
        {
            options.UseNpgsql(connectionString);
            options.AddInterceptors(
                serviceProvider.GetRequiredService<OutboxSaveChangesInterceptor>());

        });

        services.AddScoped<IWalletRepository, EfWalletRepository>();
        services.AddScoped<IOutboxBatchStore, EfOutboxBatchStore>();

        IConfigurationSection rabbitMqSection = configuration.GetSection("RabbitMq");
        if (bool.TryParse(rabbitMqSection["Enabled"], out bool rabbitMqEnabled) && rabbitMqEnabled)
        {
            var rabbitMqOptions = new RabbitMqOptions(
                rabbitMqSection["Exchange"] ?? "otus.wallets")
            {
                Host = rabbitMqSection["Host"] ?? "localhost",
                Port = int.TryParse(rabbitMqSection["Port"], out int port) ? port : 5672,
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
        }

        return services;
    }
}
