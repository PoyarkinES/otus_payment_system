using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Otus.PaymentSystem.Messaging.RabbitMq;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Otus.PaymentSystem.Messaging.RabbitMq.Tests;

public sealed class RabbitMqEventPublisherTests
{
    [Fact]
    public async Task PublishAsyncPublishesPersistentMessageWithConfirmationTracking()
    {
        PublisherContext context = CreatePublisher();
        await using RabbitMqEventPublisher publisher = context.Publisher;
        var messageId = Guid.NewGuid();
        const string routingKey = "payment.transfer.created";
        const string eventName = "Otus.PaymentSystem.Payments.Domain.Events.TransferCreated";
        const string payload = "{\"transferId\":\"d0c68449-6f97-47a1-8532-8b18829a8619\"}";
        DateTimeOffset occurredAt = new(2026, 12, 18, 9, 15, 30, TimeSpan.FromHours(3));
        using var cancellationSource = new CancellationTokenSource();

        await publisher.PublishAsync(
            routingKey,
            messageId,
            eventName,
            payload,
            occurredAt,
            cancellationSource.Token);

        var createChannelCall = Assert.Single(
            context.Connection.ReceivedCalls(),
            call => call.GetMethodInfo().Name == nameof(IConnection.CreateChannelAsync));
        var channelOptions = Assert.IsType<CreateChannelOptions>(createChannelCall.GetArguments()[0]);
        Assert.True(channelOptions.PublisherConfirmationsEnabled);
        Assert.True(channelOptions.PublisherConfirmationTrackingEnabled);

        var publishCall = Assert.Single(
            context.Channel.ReceivedCalls(),
            call => call.GetMethodInfo().Name == nameof(IChannel.BasicPublishAsync));
        object?[] arguments = publishCall.GetArguments();
        Assert.Equal("test.events", arguments[0]);
        Assert.Equal(routingKey, arguments[1]);
        Assert.True((bool)arguments[2]!);

        var properties = Assert.IsType<BasicProperties>(arguments[3]);
        Assert.Equal(messageId.ToString(), properties.MessageId);
        Assert.Equal(eventName, properties.Type);
        Assert.Equal("application/json", properties.ContentType);
        Assert.True(properties.Persistent);
        Assert.Equal(occurredAt.ToUnixTimeSeconds(), properties.Timestamp.UnixTime);
        Assert.Equal(payload, Encoding.UTF8.GetString(((ReadOnlyMemory<byte>)arguments[4]!).ToArray()));
        Assert.Equal(cancellationSource.Token, arguments[5]);
    }

    [Fact]
    public async Task PublishAsyncPropagatesReturnedPublishException()
    {
        PublisherContext context = CreatePublisher();
        await using RabbitMqEventPublisher publisher = context.Publisher;
        var expectedException = new PublishException(1, isReturn: true);
        context.Channel.BasicPublishAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<bool>(),
                Arg.Any<BasicProperties>(),
                Arg.Any<ReadOnlyMemory<byte>>(),
                Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException(expectedException));

        PublishException actualException = await Assert.ThrowsAsync<PublishException>(
            () => publisher.PublishAsync(
                "payment.transfer.created",
                Guid.NewGuid(),
                "TransferCreated",
                "{}",
                DateTimeOffset.UtcNow,
                CancellationToken.None));

        Assert.Same(expectedException, actualException);
    }

    [Fact]
    public async Task PublishAsyncInvalidatesChannelOnUnexpectedFailure()
    {
        PublisherContext context = CreatePublisher();
        await using RabbitMqEventPublisher publisher = context.Publisher;
        context.Channel.BasicPublishAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<bool>(),
                Arg.Any<BasicProperties>(),
                Arg.Any<ReadOnlyMemory<byte>>(),
                Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException(new InvalidOperationException("Channel failed.")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(
            "payment.transfer.created",
            Guid.NewGuid(),
            "TransferCreated",
            "{}",
            DateTimeOffset.UtcNow,
            CancellationToken.None));

        Assert.Contains(context.Channel.ReceivedCalls(), call =>
            call.GetMethodInfo().Name == nameof(IChannel.DisposeAsync));
    }

    [Fact]
    public async Task PublishAsyncHonorsCancellationBeforePublishing()
    {
        PublisherContext context = CreatePublisher();
        await using RabbitMqEventPublisher publisher = context.Publisher;
        using var cancellationSource = new CancellationTokenSource();
        await cancellationSource.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publisher.PublishAsync(
            "payment.transfer.created",
            Guid.NewGuid(),
            "TransferCreated",
            "{}",
            DateTimeOffset.UtcNow,
            cancellationSource.Token));

        Assert.DoesNotContain(context.Channel.ReceivedCalls(), call =>
            call.GetMethodInfo().Name == nameof(IChannel.BasicPublishAsync));
    }

    [Fact]
    public async Task DisposeAsyncDisposesChannelAndConnection()
    {
        PublisherContext context = CreatePublisher();
        await context.Publisher.PublishAsync(
            "payment.transfer.created",
            Guid.NewGuid(),
            "TransferCreated",
            "{}",
            DateTimeOffset.UtcNow,
            CancellationToken.None);

        await context.Publisher.DisposeAsync();

        Assert.Contains(context.Channel.ReceivedCalls(), call =>
            call.GetMethodInfo().Name == nameof(IChannel.DisposeAsync));
        Assert.Contains(context.Connection.ReceivedCalls(), call =>
            call.GetMethodInfo().Name == nameof(IConnection.DisposeAsync));
    }

    private static PublisherContext CreatePublisher()
    {
        IConnection connection = Substitute.For<IConnection>();
        IChannel channel = Substitute.For<IChannel>();
        connection.IsOpen.Returns(true);
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(channel));

        var publisher = new RabbitMqEventPublisher(
            new RabbitMqOptions("test.events"),
            NullLogger<RabbitMqEventPublisher>.Instance);
        SetPrivateField(publisher, "_connection", connection);

        return new PublisherContext(publisher, connection, channel);
    }

    private static void SetPrivateField<T>(object instance, string name, T value)
    {
        FieldInfo field = typeof(RabbitMqEventPublisher).GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Could not find field {name}.");
        field.SetValue(instance, value);
    }

    private sealed record PublisherContext(
        RabbitMqEventPublisher Publisher,
        IConnection Connection,
        IChannel Channel);
}