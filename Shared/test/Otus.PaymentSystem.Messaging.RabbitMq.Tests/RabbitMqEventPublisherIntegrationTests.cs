using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Otus.PaymentSystem.Messaging.RabbitMq;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Xunit;

namespace Otus.PaymentSystem.Messaging.RabbitMq.Tests;

public sealed class RabbitMqEventPublisherIntegrationTests
{
    [RabbitMqSmokeFact]
    public async Task PublishesRoutedMessageAndRejectsUnroutableMessage()
    {
        RabbitMqSmokeSettings settings = RabbitMqSmokeSettings.FromEnvironment();
        var connectionFactory = new ConnectionFactory
        {
            HostName = settings.Host,
            Port = settings.Port,
            UserName = settings.UserName,
            Password = settings.Password,
            VirtualHost = settings.VirtualHost
        };

        await using IConnection connection = await connectionFactory.CreateConnectionAsync();
        await using IChannel topologyChannel = await connection.CreateChannelAsync();

        string exchange = $"otus.smoke.{Guid.NewGuid():N}";
        string queue = $"otus.smoke.{Guid.NewGuid():N}";
        var publisher = new RabbitMqEventPublisher(
            new RabbitMqOptions(exchange)
            {
                Host = settings.Host,
                Port = settings.Port,
                UserName = settings.UserName,
                Password = settings.Password,
                VirtualHost = settings.VirtualHost
            },
            NullLogger<RabbitMqEventPublisher>.Instance);
        bool exchangeDeclared = false;
        bool queueDeclared = false;

        try
        {
            await topologyChannel.ExchangeDeclareAsync(
                exchange: exchange,
                type: ExchangeType.Topic,
                durable: true,
                autoDelete: false);
            exchangeDeclared = true;

            await topologyChannel.QueueDeclareAsync(
                queue: queue,
                durable: false,
                exclusive: false,
                autoDelete: false,
                arguments: null);
            queueDeclared = true;

            await topologyChannel.QueueBindAsync(
                queue: queue,
                exchange: exchange,
                routingKey: "smoke.#");

            await publisher.StartAsync(CancellationToken.None);

            var messageId = Guid.NewGuid();
            const string routingKey = "smoke.transfer.created";
            const string eventName = "Otus.PaymentSystem.Payments.Domain.Events.TransferCreated";
            const string payload = "{\"transferId\":\"d0c68449-6f97-47a1-8532-8b18829a8619\"}";
            DateTimeOffset occurredAt = new(2026, 12, 18, 9, 15, 30, TimeSpan.FromHours(3));

            await publisher.PublishAsync(
                routingKey,
                messageId,
                eventName,
                payload,
                occurredAt,
                CancellationToken.None);

            BasicGetResult? deliveredMessage = await topologyChannel.BasicGetAsync(
                queue,
                autoAck: true);

            Assert.NotNull(deliveredMessage);
            Assert.Equal(exchange, deliveredMessage.Exchange);
            Assert.Equal(routingKey, deliveredMessage.RoutingKey);
            Assert.Equal(messageId.ToString(), deliveredMessage.BasicProperties.MessageId);
            Assert.Equal(eventName, deliveredMessage.BasicProperties.Type);
            Assert.Equal("application/json", deliveredMessage.BasicProperties.ContentType);
            Assert.True(deliveredMessage.BasicProperties.Persistent);
            Assert.Equal(occurredAt.ToUnixTimeSeconds(), deliveredMessage.BasicProperties.Timestamp.UnixTime);
            Assert.Equal(payload, Encoding.UTF8.GetString(deliveredMessage.Body.Span));

            await Assert.ThrowsAsync<PublishReturnException>(() => publisher.PublishAsync(
                "unmatched.unroutable",
                Guid.NewGuid(),
                eventName,
                payload,
                occurredAt,
                CancellationToken.None));

            BasicGetResult? unexpectedMessage = await topologyChannel.BasicGetAsync(
                queue,
                autoAck: true);
            Assert.Null(unexpectedMessage);
        }
        finally
        {
            await publisher.DisposeAsync();

            if (queueDeclared)
            {
                await topologyChannel.QueueDeleteAsync(queue);
            }

            if (exchangeDeclared)
            {
                await topologyChannel.ExchangeDeleteAsync(exchange);
            }
        }
    }
}

public sealed class RabbitMqSmokeFactAttribute : FactAttribute
{
    public RabbitMqSmokeFactAttribute()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("OTUS_RABBITMQ_SMOKE"),
                "1",
                StringComparison.Ordinal))
        {
            Skip = "Set OTUS_RABBITMQ_SMOKE=1 and configure the RabbitMQ smoke connection to run this test.";
        }
    }
}

internal sealed record RabbitMqSmokeSettings(
    string Host,
    int Port,
    string UserName,
    string Password,
    string VirtualHost)
{
    public static RabbitMqSmokeSettings FromEnvironment()
    {
        string host = Environment.GetEnvironmentVariable("OTUS_RABBITMQ_HOST") ?? "localhost";
        string portValue = Environment.GetEnvironmentVariable("OTUS_RABBITMQ_PORT") ?? "5673";
        string userName = Environment.GetEnvironmentVariable("OTUS_RABBITMQ_USERNAME") ?? "smoke";
        string password = Environment.GetEnvironmentVariable("OTUS_RABBITMQ_PASSWORD") ?? "smoke";
        string virtualHost = Environment.GetEnvironmentVariable("OTUS_RABBITMQ_VIRTUAL_HOST") ?? "/";

        if (!int.TryParse(portValue, out int port))
        {
            throw new InvalidOperationException("OTUS_RABBITMQ_PORT must be a valid port number.");
        }

        return new RabbitMqSmokeSettings(host, port, userName, password, virtualHost);
    }
}