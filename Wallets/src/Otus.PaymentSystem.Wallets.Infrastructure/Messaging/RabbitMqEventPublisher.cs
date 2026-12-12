using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using RabbitMQ.Client.Events;
using System.Text;

namespace Otus.PaymentSystem.Wallets.Infrastructure.Messaging;

public sealed class RabbitMqEventPublisher : IIntegrationEventPublisher, IHostedService, IAsyncDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqEventPublisher> _logger;
    private readonly ConnectionFactory _connectionFactory;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private IConnection? _connection;
    private IConnection? _channelConnection;
    private IChannel? _channel;

    public RabbitMqEventPublisher(
        RabbitMqOptions options,
        ILogger<RabbitMqEventPublisher> logger)
    {
        _options = options;
        _logger = logger;
        _connectionFactory = new ConnectionFactory
        {
            HostName = options.Host,
            Port = options.Port,
            UserName = options.UserName,
            Password = options.Password,
            VirtualHost = options.VirtualHost,
            AutomaticRecoveryEnabled = true,
            ClientProvidedName = "otus-wallets-event-publisher"
        };
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await GetConnectionAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unable to connect to RabbitMQ during startup; publishing will retry later.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task PublishAsync(
        string routingKey,
        Guid messageId,
        string eventName,
        string payload,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        await _publishLock.WaitAsync(cancellationToken);

        try
        {
            IChannel channel = await GetPublisherChannelAsync(cancellationToken);

            var properties = new BasicProperties
            {
                MessageId = messageId.ToString(),
                Type = eventName,
                ContentType = "application/json",
                Timestamp = new AmqpTimestamp(occurredAt.ToUnixTimeSeconds()),
                Persistent = true
            };

            try
            {
                await channel.BasicPublishAsync(
                    exchange: _options.Exchange,
                    routingKey: routingKey,
                    mandatory: true,
                    basicProperties: properties,
                    body: Encoding.UTF8.GetBytes(payload),
                    cancellationToken: cancellationToken);
            }
            catch (PublishException)
            {
                throw;
            }
            catch
            {
                await InvalidateChannelAsync(channel);
                throw;
            }
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private async Task<IChannel> GetPublisherChannelAsync(CancellationToken cancellationToken)
    {
        IConnection connection = await GetConnectionAsync(cancellationToken);
        if (_channel is { IsOpen: true } channel && ReferenceEquals(_channelConnection, connection))
        {
            return channel;
        }

        if (_channel is not null)
        {
            await _channel.DisposeAsync();
            _channel = null;
            _channelConnection = null;
        }

        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);
        IChannel newChannel = await connection.CreateChannelAsync(channelOptions, cancellationToken);
        newChannel.BasicReturnAsync += OnBasicReturnAsync;
        _channel = newChannel;
        _channelConnection = connection;
        return newChannel;
    }

    private Task OnBasicReturnAsync(object sender, BasicReturnEventArgs eventArgs)
    {
        _logger.LogError(
            "RabbitMQ returned unroutable message {MessageId}: {ReplyCode} {ReplyText}; exchange {Exchange}, routing key {RoutingKey}.",
            eventArgs.BasicProperties.MessageId,
            eventArgs.ReplyCode,
            eventArgs.ReplyText,
            eventArgs.Exchange,
            eventArgs.RoutingKey);
        return Task.CompletedTask;
    }

    private async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true } connection)
        {
            return connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true } openConnection)
            {
                return openConnection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            IConnection newConnection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
            try
            {
                await using IChannel channel = await newConnection.CreateChannelAsync(
                    cancellationToken: cancellationToken);
                await channel.ExchangeDeclareAsync(
                    exchange: _options.Exchange,
                    type: ExchangeType.Topic,
                    durable: true,
                    autoDelete: false,
                    cancellationToken: cancellationToken);
                _connection = newConnection;
                return newConnection;
            }
            catch
            {
                await newConnection.DisposeAsync();
                throw;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    private async Task InvalidateChannelAsync(IChannel channel)
    {
        if (ReferenceEquals(_channel, channel))
        {
            _channel = null;
            _channelConnection = null;
            try
            {
                await channel.DisposeAsync();
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Failed to dispose a RabbitMQ publisher channel.");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _publishLock.WaitAsync();
        try
        {
            if (_channel is not null)
            {
                await _channel.DisposeAsync();
                _channel = null;
                _channelConnection = null;
            }

            await _connectionLock.WaitAsync();
            try
            {
                if (_connection is not null)
                {
                    await _connection.DisposeAsync();
                    _connection = null;
                }
            }
            finally
            {
                _connectionLock.Release();
            }
        }
        finally
        {
            _publishLock.Release();
            _publishLock.Dispose();
            _connectionLock.Dispose();
        }
    }
}