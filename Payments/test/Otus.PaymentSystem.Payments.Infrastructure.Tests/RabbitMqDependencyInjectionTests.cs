using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Otus.PaymentSystem.Messaging.RabbitMq;
using Otus.PaymentSystem.Payments.Infrastructure;
using Otus.PaymentSystem.Payments.Infrastructure.Messaging;
using Otus.PaymentSystem.Payments.Infrastructure.Persistence.OutboxHandling;

namespace Otus.PaymentSystem.Payments.Infrastructure.Tests;

public class RabbitMqDependencyInjectionTests
{
    [Fact]
    public void AddPaymentsInfrastructure_WhenRabbitMqDisabled_DoesNotRegisterRabbitMqServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PaymentsDb"] = "Host=localhost;Port=5434;Database=otus_payments_test;Username=postgres;Password=postgres",
                ["RabbitMq:Enabled"] = "false"
            })
            .Build();
        var services = new ServiceCollection();

        services.AddPaymentsInfrastructure(configuration);

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(RabbitMqOptions));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(RabbitMqEventPublisher));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IIntegrationEventPublisher));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IHostedService));
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IOutboxBatchStore) &&
            descriptor.ImplementationType == typeof(EfOutboxBatchStore));
    }

    [Fact]
    public void AddPaymentsInfrastructure_WhenRabbitMqEnabled_RegistersSharedPublisherAndOutboxPublisher()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PaymentsDb"] = "Host=localhost;Port=5434;Database=otus_payments_test;Username=postgres;Password=postgres",
                ["RabbitMq:Enabled"] = "true",
                ["RabbitMq:Host"] = "rabbitmq.test",
                ["RabbitMq:Port"] = "5673",
                ["RabbitMq:UserName"] = "payments-test",
                ["RabbitMq:Password"] = "secret-test",
                ["RabbitMq:VirtualHost"] = "/payments",
                ["RabbitMq:Exchange"] = "otus.payments"
            })
            .Build();
        var services = new ServiceCollection();

        services.AddPaymentsInfrastructure(configuration);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IOutboxBatchStore));
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IIntegrationEventPublisher) &&
            descriptor.ImplementationFactory is not null);

        ServiceDescriptor rabbitMqOptionsDescriptor = Assert.Single(services,
            descriptor => descriptor.ServiceType == typeof(RabbitMqOptions));
        Assert.NotNull(rabbitMqOptionsDescriptor.ImplementationInstance);

        var options = Assert.IsType<RabbitMqOptions>(rabbitMqOptionsDescriptor.ImplementationInstance);
        Assert.Equal("rabbitmq.test", options.Host);
        Assert.Equal(5673, options.Port);
        Assert.Equal("payments-test", options.UserName);
        Assert.Equal("secret-test", options.Password);
        Assert.Equal("/payments", options.VirtualHost);
        Assert.Equal("otus.payments", options.Exchange);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IHostedService) &&
            descriptor.ImplementationFactory is not null);
        Assert.Equal(2, services.Count(descriptor => descriptor.ServiceType == typeof(IHostedService)));
    }
}
