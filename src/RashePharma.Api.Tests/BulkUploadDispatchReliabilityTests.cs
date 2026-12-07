using Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;
using RashePharma.Domain.Enums;
using RashePharma.Infrastructure.Configurations;
using RashePharma.Infrastructure.Repositories;
using RashePharma.Infrastructure.Services;
using RashePharma.Infrastructure.Workers;
using RashePharma.Application.Interfaces;

namespace RashePharma.Api.Tests;

public sealed class BulkUploadDispatchReliabilityTests
{
    [Fact]
    public void WorkerServiceRegistration_ValidatesAllConstructorDependencies()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Server=localhost;Database=RashePharmaTests;User Id=test;Password=not-used;TrustServerCertificate=True",
                ["Storage:RootPath"] = Path.Combine(Path.GetTempPath(), "rasheepharma-test-uploads"),
                ["RabbitMQ:Host"] = "localhost",
                ["RabbitMQ:Port"] = "5672",
                ["RabbitMQ:Username"] = "test",
                ["RabbitMQ:Password"] = "test",
                ["RabbitMQ:BulkUploadQueueName"] = "bulk-upload"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBulkUploadWorkerServices(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IExchangeRateService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IBulkUploadService>());
    }

    [Fact]
    public async Task Consumer_AcknowledgesDelivery_WhenSqlClaimThrows()
    {
        var repository = new Mock<IBulkUploadRepository>();
        repository
            .Setup(x => x.ClaimJobAsync(42, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SQL claim failed"));

        await using var provider = CreateConsumerProvider(repository.Object);
        var consumer = provider.GetRequiredService<BulkUploadRabbitMqConsumer>();
        var channel = new Mock<IChannel>();
        channel.SetupGet(x => x.IsOpen).Returns(true);
        var args = CreateDelivery(42);

        var handle = typeof(BulkUploadRabbitMqConsumer).GetMethod(
            "HandleMessageAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        await (Task)handle.Invoke(consumer, [args, channel.Object, CancellationToken.None])!;

        channel.Verify(x => x.BasicAckAsync(
            args.DeliveryTag,
            false,
            It.IsAny<CancellationToken>()), Times.Once);
        channel.Verify(x => x.BasicNackAsync(
            It.IsAny<ulong>(),
            It.IsAny<bool>(),
            It.IsAny<bool>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Consumer_RejectsDelivery_WhenFailureOccursAfterSqlClaim()
    {
        var claimToken = Guid.NewGuid().ToString("N");
        var repository = new Mock<IBulkUploadRepository>();
        repository
            .Setup(x => x.ClaimJobAsync(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BulkUploadJob
            {
                Id = 42,
                Status = BulkUploadStatus.Processing,
                ClaimToken = claimToken,
                AttemptCount = 1,
                LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
            });

        var service = new Mock<IBulkUploadService>();
        service
            .Setup(x => x.ProcessAsync(42, claimToken, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Bulk upload processing failed"));

        await using var provider = CreateConsumerProvider(repository.Object, service.Object);
        var consumer = provider.GetRequiredService<BulkUploadRabbitMqConsumer>();
        var channel = new Mock<IChannel>();
        channel.SetupGet(x => x.IsOpen).Returns(true);
        var args = CreateDelivery(42);

        var handle = typeof(BulkUploadRabbitMqConsumer).GetMethod(
            "HandleMessageAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        await (Task)handle.Invoke(consumer, [args, channel.Object, CancellationToken.None])!;

        service.Verify(x => x.ProcessAsync(42, claimToken, It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(x => x.GetByIdAsync(42, It.IsAny<CancellationToken>()), Times.Once);
        channel.Verify(x => x.BasicNackAsync(
            args.DeliveryTag,
            false,
            false,
            It.IsAny<CancellationToken>()), Times.Once);
        channel.Verify(x => x.BasicAckAsync(
            It.IsAny<ulong>(),
            It.IsAny<bool>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Consumer_AcknowledgesDuplicate_WhenJobIsAlreadyProcessing()
    {
        var repository = new Mock<IBulkUploadRepository>();
        repository
            .Setup(x => x.ClaimJobAsync(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync((BulkUploadJob?)null);
        repository
            .Setup(x => x.GetByIdAsync(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BulkUploadJob
            {
                Id = 42,
                Status = BulkUploadStatus.Processing,
                ClaimToken = "other-worker",
                LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(1)
            });

        await using var provider = CreateConsumerProvider(repository.Object);
        var consumer = provider.GetRequiredService<BulkUploadRabbitMqConsumer>();
        var channel = new Mock<IChannel>();
        channel.SetupGet(x => x.IsOpen).Returns(true);
        var args = CreateDelivery(42);

        var handle = typeof(BulkUploadRabbitMqConsumer).GetMethod(
            "HandleMessageAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        await (Task)handle.Invoke(consumer, [args, channel.Object, CancellationToken.None])!;

        channel.Verify(x => x.BasicAckAsync(
            args.DeliveryTag,
            false,
            It.IsAny<CancellationToken>()), Times.Once);
        channel.Verify(x => x.BasicNackAsync(
            It.IsAny<ulong>(),
            It.IsAny<bool>(),
            It.IsAny<bool>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void ProgressUpdate_DoesNotMarkLeaseOwnershipFieldsAsModified()
    {
        var options = new DbContextOptionsBuilder<LeaseMetadataTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        using var context = new LeaseMetadataTestDbContext(options);
        var job = new BulkUploadJob
        {
            Id = 42,
            Status = BulkUploadStatus.Processing,
            ClaimToken = "active-claim",
            AttemptCount = 3,
            LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(2),
            HeartbeatAtUtc = DateTime.UtcNow
        };

        context.BulkUploadJobs.Attach(job);
        context.Entry(job).State = EntityState.Modified;

        BulkUploadRepository.PreserveLeaseMetadata(context.Entry(job));

        Assert.False(context.Entry(job).Property(x => x.ClaimToken).IsModified);
        Assert.False(context.Entry(job).Property(x => x.AttemptCount).IsModified);
        Assert.False(context.Entry(job).Property(x => x.LeaseExpiresAtUtc).IsModified);
        Assert.False(context.Entry(job).Property(x => x.HeartbeatAtUtc).IsModified);
        Assert.True(context.Entry(job).Property(x => x.ProcessedRecords).IsModified);
    }

    [Fact]
    public void RetryWait_UsesScheduledRetryInsteadOfLongRecoveryInterval()
    {
        var now = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
        var retryAt = now.AddSeconds(15);

        var wait = BulkUploadDispatchOutboxDispatcher.CalculateWaitDuration(retryAt, now);

        Assert.Equal(TimeSpan.FromSeconds(15), wait);
    }

    [Fact]
    public void RetryWait_CapsLongRetryAtRecoveryInterval()
    {
        var now = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
        var retryAt = now.AddMinutes(10);

        var wait = BulkUploadDispatchOutboxDispatcher.CalculateWaitDuration(
            retryAt, now, TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromSeconds(60), wait);
    }

    [Fact]
    public void RetryWait_UsesRecoveryIntervalWhenNoRetryIsScheduled()
    {
        var now = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);

        var wait = BulkUploadDispatchOutboxDispatcher.CalculateWaitDuration(
            null, now, TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromSeconds(60), wait);
    }

    [Fact]
    public void RetryWait_ReturnsImmediatelyWhenRetryIsAlreadyDue()
    {
        var now = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
        var retryAt = now.AddSeconds(-1);

        var wait = BulkUploadDispatchOutboxDispatcher.CalculateWaitDuration(retryAt, now);

        Assert.Equal(TimeSpan.Zero, wait);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 30)]
    [InlineData(10, 30)]
    public void RabbitMqReconnectDelay_UsesExponentialBackoffWithThirtySecondCap(
        int attempt,
        int expectedSeconds)
    {
        var method = typeof(BulkUploadRabbitMqConsumer).GetMethod(
            "CalculateReconnectDelay",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;

        var delay = (TimeSpan)method.Invoke(null, [attempt])!;

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }

    private static ServiceProvider CreateConsumerProvider(
        IBulkUploadRepository repository,
        IBulkUploadService? bulkUploadService = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IBulkUploadRepository>(_ => repository);
        services.AddScoped<IBulkUploadService>(_ => bulkUploadService ?? Mock.Of<IBulkUploadService>());
        services.Configure<RabbitMqOptions>(_ => { });
        services.AddSingleton<BulkUploadRabbitMqConsumer>();
        return services.BuildServiceProvider();
    }

    private static BasicDeliverEventArgs CreateDelivery(int jobId)
{
    var properties = new BasicProperties
    {
        CorrelationId = jobId.ToString()
    };

    return new BasicDeliverEventArgs(
        "bulk-upload",
        1,
        false,
        string.Empty,
        "bulk-upload",
        properties,
        ReadOnlyMemory<byte>.Empty,
        CancellationToken.None);
}

    private sealed class LeaseMetadataTestDbContext(
        DbContextOptions<LeaseMetadataTestDbContext> options) : DbContext(options)
    {
        public DbSet<BulkUploadJob> BulkUploadJobs => Set<BulkUploadJob>();
    }
}
