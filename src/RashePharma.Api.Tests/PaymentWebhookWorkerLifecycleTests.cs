using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Workers;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class PaymentWebhookWorkerLifecycleTests
{
    [Fact]
    public async Task WorkerRestart_ReclaimsInterruptedEvent_AndCompletesWithNewLease()
    {
        var firstLease = Guid.NewGuid();
        var replacementLease = Guid.NewGuid();
        var firstProcessingStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementCompleted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var firstClaim = NewClaim(firstLease);
        var replacementClaim = NewClaim(replacementLease);

        var repository = new Mock<IPaymentWebhookEventRepository>(MockBehavior.Strict);
        repository.SetupSequence(x => x.ClaimBatchAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { firstClaim })
            .ReturnsAsync(new[] { replacementClaim })
            .ReturnsAsync(Array.Empty<PaymentWebhookEvent>());
        repository.Setup(x => x.RenewLeaseAsync(
                It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        repository.Setup(x => x.MarkProcessedAsync(
                replacementClaim.Id, replacementLease, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .Callback(() => replacementCompleted.TrySetResult());
        repository.Setup(x => x.MarkFailedAsync(
                It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<DateTime>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var processor = new Mock<IPaymentWebhookProcessor>(MockBehavior.Strict);
        var processCallCount = 0;
        processor.Setup(x => x.ProcessAsync(
                It.IsAny<PaymentWebhookEvent>(), It.IsAny<CancellationToken>()))
            .Returns(async (PaymentWebhookEvent _, CancellationToken cancellationToken) =>
            {
                if (Interlocked.Increment(ref processCallCount) == 1)
                {
                    firstProcessingStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
            });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IPaymentWebhookEventRepository>(_ => repository.Object);
        services.AddScoped<IPaymentWebhookProcessor>(_ => processor.Object);
        using var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        var firstWorker = new PaymentWebhookWorker(
            scopeFactory, NullLogger<PaymentWebhookWorker>.Instance);
        await firstWorker.StartAsync(CancellationToken.None);
        await firstProcessingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Simulate host/process shutdown while the first worker is inside processing.
        using (var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            await firstWorker.StopAsync(stopTimeout.Token);

        var restartedWorker = new PaymentWebhookWorker(
            scopeFactory, NullLogger<PaymentWebhookWorker>.Instance);
        await restartedWorker.StartAsync(CancellationToken.None);
        try
        {
            await replacementCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            using (var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                await restartedWorker.StopAsync(stopTimeout.Token);
        }

        repository.Verify(x => x.ClaimBatchAsync(1, It.IsAny<CancellationToken>()), Times.AtLeast(2));
        repository.Verify(x => x.MarkProcessedAsync(
            replacementClaim.Id, replacementLease, It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(x => x.MarkProcessedAsync(
            firstClaim.Id, firstLease, It.IsAny<CancellationToken>()), Times.Never);
        processor.Verify(x => x.ProcessAsync(
            It.IsAny<PaymentWebhookEvent>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private static PaymentWebhookEvent NewClaim(Guid leaseToken) => new()
    {
        Id = 42,
        Provider = "PayPal",
        ProviderEventId = "worker-restart-test",
        EventType = "PAYMENT.CAPTURE.COMPLETED",
        Payload = "{}",
        Status = "Processing",
        AttemptCount = 2,
        LeaseToken = leaseToken,
        ProcessingStartedAtUtc = DateTime.UtcNow
    };
}
