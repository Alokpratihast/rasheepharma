using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Infrastructure.Workers;

/// <summary>Polls the durable webhook inbox and delegates provider-specific processing.</summary>
public sealed class PaymentWebhookWorker : BackgroundService
{
    private const int MaxAttempts = 8;
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LeaseHeartbeatInterval = TimeSpan.FromMinutes(1);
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
                IReadOnlyList<PaymentWebhookEvent> batch;
                using (var claimScope = _scopeFactory.CreateScope())
                {
                    var repository = claimScope.ServiceProvider
                        .GetRequiredService<IPaymentWebhookEventRepository>();
                    // Claim one event at a time. A sequentially processed batch can
                    // let later events' leases expire before processing even begins.
                    batch = await repository.ClaimBatchAsync(1, stoppingToken);
                }

                if (batch.Count == 0)
                {
                    await Task.Delay(IdlePollInterval, stoppingToken);
                    continue;
                }

                var item = batch[0];
                if (item.LeaseToken is not Guid leaseToken)
                {
                    _logger.LogError(
                        "Claimed payment webhook event {EventId} without a lease token; skipping unsafe completion.",
                        item.Id);
                    continue;
                }

                await ProcessClaimedEventAsync(item, leaseToken, stoppingToken);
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

    private async Task ProcessClaimedEventAsync(
        PaymentWebhookEvent item,
        Guid leaseToken,
        CancellationToken stoppingToken)
    {
        using var processingCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var leaseLost = 0;
        var heartbeatTask = MaintainLeaseAsync(
            item.Id, leaseToken, processingCts, heartbeatCts.Token, () => Interlocked.Exchange(ref leaseLost, 1));

        Exception? processingError = null;
        try
        {
            // The processor and heartbeat deliberately use different scopes/DbContexts.
            using var processingScope = _scopeFactory.CreateScope();
            var processor = processingScope.ServiceProvider
                .GetRequiredService<IPaymentWebhookProcessor>();
            await processor.ProcessAsync(item, processingCts.Token);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (Volatile.Read(ref leaseLost) == 1)
        {
            _logger.LogWarning(
                "Stopped processing payment webhook event {EventId} after its lease was lost.",
                item.Id);
            return;
        }
        catch (Exception ex)
        {
            processingError = ex;
        }
        finally
        {
            heartbeatCts.Cancel();
            try
            {
                await heartbeatTask;
            }
            catch (OperationCanceledException) when (heartbeatCts.IsCancellationRequested)
            {
                // Expected when processing finishes or the host is stopping.
            }
        }

        stoppingToken.ThrowIfCancellationRequested();

        // Never let a worker whose lease renewal failed write a terminal/retry state.
        if (Volatile.Read(ref leaseLost) == 1)
        {
            _logger.LogWarning(
                "Skipped completion update for payment webhook event {EventId}; lease ownership was lost.",
                item.Id);
            return;
        }

        using var completionScope = _scopeFactory.CreateScope();
        var repository = completionScope.ServiceProvider
            .GetRequiredService<IPaymentWebhookEventRepository>();

        if (processingError is null)
        {
            var markedProcessed = await repository.MarkProcessedAsync(item.Id, leaseToken, stoppingToken);
            if (!markedProcessed)
            {
                _logger.LogWarning(
                    "Payment webhook event {EventId} was processed by a worker whose lease is no longer current. A newer owner controls the inbox state.",
                    item.Id);
            }

            return;
        }

        var terminal = item.AttemptCount >= MaxAttempts;
        var delayMinutes = Math.Min(60, Math.Pow(2, Math.Min(item.AttemptCount, 6)));
        _logger.LogError(
            processingError,
            "Payment webhook event {EventId} failed on attempt {Attempt}.",
            item.Id,
            item.AttemptCount);

        var markedFailed = await repository.MarkFailedAsync(
            item.Id,
            leaseToken,
            processingError.Message,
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

    private async Task MaintainLeaseAsync(
        long eventId,
        Guid leaseToken,
        CancellationTokenSource processingCts,
        CancellationToken heartbeatToken,
        Action markLeaseLost)
    {
        try
        {
            while (true)
            {
                await Task.Delay(LeaseHeartbeatInterval, heartbeatToken);

                using var heartbeatScope = _scopeFactory.CreateScope();
                var repository = heartbeatScope.ServiceProvider
                    .GetRequiredService<IPaymentWebhookEventRepository>();
                var renewed = await repository.RenewLeaseAsync(eventId, leaseToken, heartbeatToken);

                if (renewed)
                    continue;

                markLeaseLost();
                _logger.LogWarning(
                    "Payment webhook event {EventId} lease is no longer owned by this worker.",
                    eventId);
                processingCts.Cancel();
                return;
            }
        }
        catch (OperationCanceledException) when (heartbeatToken.IsCancellationRequested)
        {
            // Normal shutdown after processing completes or the host stops.
        }
        catch (Exception ex)
        {
            // If renewal cannot be confirmed, stop work rather than risk side effects
            // after the lease expires and another worker takes ownership.
            markLeaseLost();
            _logger.LogError(
                ex,
                "Could not renew payment webhook event {EventId} lease; cancelling processing.",
                eventId);
            processingCts.Cancel();
        }
    }
}
