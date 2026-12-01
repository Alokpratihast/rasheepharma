using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Enums;
using RashePharma.Infrastructure.Configurations;
using RashePharma.Infrastructure.Services;

namespace RashePharma.Infrastructure.Workers;

public sealed class BulkUploadRabbitMqConsumer : BackgroundService
{
    private static readonly TimeSpan JobLeaseDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

    private readonly RabbitMqOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BulkUploadRabbitMqConsumer> _logger;

    public BulkUploadRabbitMqConsumer(
        IOptions<RabbitMqOptions> options,
        IServiceScopeFactory scopeFactory,
        ILogger<BulkUploadRabbitMqConsumer> logger)
    {
        _options = options.Value;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Starting bulk upload RabbitMQ consumer for queue {QueueName} on {Host}:{Port}.",
            _options.BulkUploadQueueName,
            _options.Host,
            _options.Port);

        var connection = await RabbitMqBulkUploadPublisher
            .CreateFactory(_options)
            .CreateConnectionAsync(stoppingToken);
        await using (connection)
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken))
        {
            await RabbitMqTopology.DeclareAsync(channel, _options, stoppingToken);
            await channel.BasicQosAsync(0, 1, global: false, cancellationToken: stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += (_, args) => HandleMessageAsync(args, channel, stoppingToken);
            var consumerTag = await channel.BasicConsumeAsync(
                queue: _options.BulkUploadQueueName,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            _logger.LogInformation(
                "Bulk upload RabbitMQ consumer registered. ConsumerTag={ConsumerTag}, Queue={QueueName}, Prefetch=1.",
                consumerTag,
                _options.BulkUploadQueueName);

            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Host is stopping.
            }
            finally
            {
                if (channel.IsOpen)
                    await channel.BasicCancelAsync(consumerTag, cancellationToken: CancellationToken.None);
            }
        }
    }

    private async Task HandleMessageAsync(
        BasicDeliverEventArgs args,
        IChannel channel,
        CancellationToken stoppingToken)
    {
        var correlationId = args.BasicProperties.CorrelationId;
        if (!int.TryParse(correlationId, out var jobId) || jobId <= 0)
        {
            _logger.LogWarning(
                "Rejecting bulk upload delivery {DeliveryTag}: invalid correlation id {CorrelationId}.",
                args.DeliveryTag,
                correlationId);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false,
                cancellationToken: stoppingToken);
            return;
        }

        _logger.LogInformation(
            "Received bulk upload delivery. JobId={JobId}, DeliveryTag={DeliveryTag}, Redelivered={Redelivered}.",
            jobId,
            args.DeliveryTag,
            args.Redelivered);

        var claimedJobId = (int?)null;
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IBulkUploadRepository>();
            var service = scope.ServiceProvider.GetRequiredService<IBulkUploadService>();

            _logger.LogInformation("Attempting SQL claim for bulk upload job {JobId}.", jobId);
            var job = await repository.ClaimJobAsync(jobId, stoppingToken);
            if (job is null)
            {
                var current = await repository.GetByIdAsync(jobId, stoppingToken);
                if (current is null)
                {
                    _logger.LogWarning("Bulk upload message references missing job {JobId}; rejecting delivery.", jobId);
                    await channel.BasicNackAsync(args.DeliveryTag, false, false, stoppingToken);
                    return;
                }

                if (current.Status == BulkUploadStatus.Pending)
                {
                    _logger.LogWarning(
                        "Pending job {JobId} could not be claimed. Rejecting delivery for SQL outbox recovery.",
                        jobId);
                    await channel.BasicNackAsync(args.DeliveryTag, false, false, stoppingToken);
                    return;
                }

                _logger.LogInformation(
                    "Job {JobId} is already in state {Status}; acknowledging duplicate delivery.",
                    jobId,
                    current.Status);
                await channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                return;
            }

            claimedJobId = job.Id;
            if (string.IsNullOrWhiteSpace(job.ClaimToken))
                throw new InvalidOperationException($"Claim token missing for bulk upload job {jobId}.");

            _logger.LogInformation(
                "Claimed bulk upload job {JobId}. Attempt={AttemptCount}; processing begins.",
                job.Id,
                job.AttemptCount);

            using var processingCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var heartbeat = RenewLeaseLoopAsync(job.Id, job.ClaimToken, heartbeatCts.Token, processingCts);

            try
            {
                await service.ProcessAsync(job.Id, job.ClaimToken, processingCts.Token);
                await channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                _logger.LogInformation("Bulk upload job {JobId} processing completed and delivery acknowledged.", job.Id);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (processingCts.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Bulk upload job {JobId} lost its lease; rejecting delivery for SQL outbox recovery.",
                    job.Id);
                await channel.BasicNackAsync(args.DeliveryTag, false, false, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Bulk upload job {JobId} processing failed.", job.Id);
                var terminalStatePersisted = false;
                try
                {
                    await using var verificationScope = _scopeFactory.CreateAsyncScope();
                    var verificationRepository = verificationScope.ServiceProvider.GetRequiredService<IBulkUploadRepository>();
                    var current = await verificationRepository.GetByIdAsync(job.Id, stoppingToken);
                    terminalStatePersisted = current?.Status is
                        BulkUploadStatus.Failed or
                        BulkUploadStatus.Completed or
                        BulkUploadStatus.CompletedWithErrors;
                }
                catch (Exception stateException)
                {
                    _logger.LogError(stateException, "Could not verify persisted state for bulk upload job {JobId}.", job.Id);
                }

                if (terminalStatePersisted)
                {
                    await channel.BasicAckAsync(args.DeliveryTag, false, stoppingToken);
                    _logger.LogWarning(
                        "Job {JobId} is already terminal after processing exception; delivery acknowledged.",
                        job.Id);
                }
                else
                {
                    // SQL outbox recovery republishes after the processing lease expires.
                    await channel.BasicNackAsync(args.DeliveryTag, false, false, stoppingToken);
                    _logger.LogWarning(
                        "Job {JobId} is not terminal after processing exception; delivery rejected for outbox recovery.",
                        job.Id);
                }
            }
            finally
            {
                await heartbeatCts.CancelAsync();
                try
                {
                    await heartbeat;
                }
                catch (OperationCanceledException) when (heartbeatCts.IsCancellationRequested)
                {
                    // Expected when processing ends before the next heartbeat.
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unhandled bulk upload delivery failure. JobId={JobId}, DeliveryTag={DeliveryTag}, ClaimedJobId={ClaimedJobId}.",
                jobId,
                args.DeliveryTag,
                claimedJobId);

            if (channel.IsOpen)
            {
                try
                {
                    if (claimedJobId is null)
                    {
                        // A failed SQL claim leaves the job Pending. ACK this delivery
                        // so one bad callback does not pin the prefetch=1 consumer.
                        // The SQL outbox remains authoritative and will republish it
                        // during its next recovery interval.
                        await channel.BasicAckAsync(
                            args.DeliveryTag,
                            multiple: false,
                            cancellationToken: stoppingToken);
                        _logger.LogWarning(
                            "Acknowledged delivery after pre-claim failure for job {JobId}; SQL outbox recovery will retry it.",
                            jobId);
                    }
                    else
                    {
                        // The job is Processing with a persisted lease. Dead-letter this
                        // delivery; the outbox will republish after that lease expires.
                        await channel.BasicNackAsync(
                            args.DeliveryTag,
                            multiple: false,
                            requeue: false,
                            cancellationToken: stoppingToken);
                        _logger.LogWarning(
                            "Rejected delivery after post-claim failure for job {JobId}; SQL outbox recovery will retry after lease expiry.",
                            jobId);
                    }
                }
                catch (Exception dispositionException)
                {
                    _logger.LogError(
                        dispositionException,
                        "Could not settle failed bulk upload delivery. JobId={JobId}, DeliveryTag={DeliveryTag}.",
                        jobId,
                        args.DeliveryTag);
                    throw;
                }
            }
        }
    }

    private async Task RenewLeaseLoopAsync(
        int jobId,
        string claimToken,
        CancellationToken heartbeatToken,
        CancellationTokenSource processingCts)
    {
        while (true)
        {
            await Task.Delay(HeartbeatInterval, heartbeatToken);
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<IBulkUploadRepository>();
                if (await repository.TryRenewLeaseAsync(jobId, claimToken, JobLeaseDuration, heartbeatToken))
                    continue;
                _logger.LogWarning("Lease renewal returned false for bulk upload job {JobId}.", jobId);
            }
            catch (OperationCanceledException) when (heartbeatToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lease renewal failed for bulk upload job {JobId}.", jobId);
            }

            await processingCts.CancelAsync();
            return;
        }
    }
}
