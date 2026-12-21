using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Infrastructure.Workers;

/// <summary>Polls the durable webhook inbox and delegates provider-specific processing.</summary>
public sealed class PaymentWebhookWorker : BackgroundService
{
    private const int MaxAttempts = 8;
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
                    if (item.LeaseToken is not Guid leaseToken)
                    {
                        _logger.LogError(
                            "Claimed payment webhook event {EventId} without a lease token; skipping unsafe completion.",
                            item.Id);
                        continue;
                    }

                    try
                    {
                        await processor.ProcessAsync(item, stoppingToken);

                        var markedProcessed = await repository.MarkProcessedAsync(
                            item.Id, leaseToken, stoppingToken);

                        if (!markedProcessed)
                        {
                            _logger.LogWarning(
                                "Payment webhook event {EventId} was processed by a worker whose lease is no longer current. A newer owner controls the inbox state.",
                                item.Id);
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        // Leave the lease in Processing. Another worker can reclaim it after lease expiry.
                        throw;
                    }
                    catch (Exception ex)
                    {
                        var terminal = item.AttemptCount >= MaxAttempts;
                        var delayMinutes = Math.Min(60, Math.Pow(2, Math.Min(item.AttemptCount, 6)));
                        _logger.LogError(
                            ex,
                            "Payment webhook event {EventId} failed on attempt {Attempt}.",
                            item.Id,
                            item.AttemptCount);

                        var markedFailed = await repository.MarkFailedAsync(
                            item.Id,
                            leaseToken,
                            ex.Message,
                            DateTime.UtcNow.AddMinutes(delayMinutes),
                            terminal,
                            stoppingToken);

                        if (!markedFailed)
                        {
                            _logger.LogWarning(
                                "Ignored failure update for payment webhook event {EventId} because this worker no longer owns its lease.",
                                item.Id);
                        }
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
