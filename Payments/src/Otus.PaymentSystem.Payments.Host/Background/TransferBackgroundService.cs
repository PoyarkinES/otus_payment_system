using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.Payments.Application.Services;

namespace Otus.PaymentSystem.Payments.Host.Background;

public sealed class TransferBackgroundService(
    ChannelTransferWorkChannel workChannel,
    IServiceScopeFactory scopeFactory,
    ILogger<TransferBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in workChannel.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var orchestrator = scope.ServiceProvider.GetRequiredService<TransferOrchestrator>();
                await orchestrator.ProcessAsync(item, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Background processing failed for transfer {TransferId}", item.TransferId);
            }
        }
    }
}
