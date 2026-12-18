using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Infrastructure.Workers;

/// <summary>Polls the durable webhook inbox and delegates provider-specific processing.</summary>
public sealed class PaymentWebhookWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PaymentWebhookWorker> _logger;

    public PaymentWebhookWorker(IServiceScopeFactory scopeFactory, ILogger<PaymentWebhookWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<IPaymentWebhookEventRepository>();
                var processor = scope.ServiceProvider.GetRequiredService<IPaymentWebhookProcessor>();
                var batch = await repository.ClaimBatchAsync(10, stoppingToken);

                if (batch.Count == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                    continue;
                }

                foreach (var item in batch)
                {
                    try
                    {
                        await processor.ProcessAsync(item, stoppingToken);
                        await repository.MarkProcessedAsync(item.Id, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        var terminal = item.AttemptCount >= 8;
                        var delayMinutes = Math.Min(60, Math.Pow(2, Math.Min(item.AttemptCount, 6)));
                        _logger.LogError(ex, "Payment webhook event {EventId} failed on attempt {Attempt}.", item.Id, item.AttemptCount);
                        await repository.MarkFailedAsync(item.Id, ex.Message, DateTime.UtcNow.AddMinutes(delayMinutes), terminal, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Payment webhook worker iteration failed.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
