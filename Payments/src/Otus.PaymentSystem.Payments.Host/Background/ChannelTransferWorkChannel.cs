using System.Threading.Channels;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using Otus.PaymentSystem.Payments.Application.Contracts;

namespace Otus.PaymentSystem.Payments.Host.Background;

public sealed class ChannelTransferWorkChannel : ITransferWorkChannel
{
    private readonly Channel<TransferWorkItem> _channel = Channel.CreateUnbounded<TransferWorkItem>(
        new UnboundedChannelOptions { SingleReader = true });

    public IAsyncEnumerable<TransferWorkItem> ReadAllAsync(CancellationToken ct) =>
        _channel.Reader.ReadAllAsync(ct);

    public ValueTask EnqueueAsync(TransferWorkItem item, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(item, ct);
}
