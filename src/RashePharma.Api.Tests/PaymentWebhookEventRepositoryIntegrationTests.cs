using Xunit;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;
using RashePharma.Infrastructure.Repositories;

namespace RashePharma.Api.Tests;

[Collection("Database integration")]
public sealed class PaymentWebhookEventRepositoryIntegrationTests
{
    private const string RequiredDatabase = "RashePharmaDb_IntegrationTests";
    private readonly string _connectionString;

    public PaymentWebhookEventRepositoryIntegrationTests()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Set ConnectionStrings__DefaultConnection before running SQL Server integration tests.");

        var builder = new SqlConnectionStringBuilder(connectionString);
        if (!string.Equals(builder.InitialCatalog, RequiredDatabase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Payment webhook integration tests may run only against {RequiredDatabase}. Current database: {builder.InitialCatalog}");

        _connectionString = connectionString;
    }

    [Fact]
    public async Task EnqueueIfNewAsync_SequentialDuplicate_ReturnsFalse_AndPersistsOneRow()
    {
        var providerEventId = $"sequential-{Guid.NewGuid():N}";
        await using var db = CreateContext(_connectionString);
        var repository = new PaymentWebhookEventRepository(db);

        var first = await repository.EnqueueIfNewAsync(CreateEvent(providerEventId));
        var duplicate = await repository.EnqueueIfNewAsync(CreateEvent(providerEventId));

        Assert.True(first);
        Assert.False(duplicate);
        Assert.Equal(
            1,
            await db.PaymentWebhookEvents.CountAsync(
                x => x.Provider == "PayPal" && x.ProviderEventId == providerEventId));
    }

    [Fact]
    public async Task EnqueueIfNewAsync_ConcurrentDuplicate_ReturnsOneAccepted_AndPersistsOneRow()
    {
        var providerEventId = $"concurrent-{Guid.NewGuid():N}";

        async Task<bool> EnqueueAsync()
        {
            await using var db = CreateContext(_connectionString);
            var repository = new PaymentWebhookEventRepository(db);
            return await repository.EnqueueIfNewAsync(CreateEvent(providerEventId));
        }

        var results = await Task.WhenAll(EnqueueAsync(), EnqueueAsync());

        Assert.Single(results, accepted => accepted);
        Assert.Single(results, accepted => !accepted);

        await using var verifyDb = CreateContext(_connectionString);
        Assert.Equal(
            1,
            await verifyDb.PaymentWebhookEvents.CountAsync(
                x => x.Provider == "PayPal" && x.ProviderEventId == providerEventId));
    }

    [Fact]
    public async Task EnqueueIfNewAsync_DatabaseUnavailable_PropagatesFailure()
    {
        var builder = new SqlConnectionStringBuilder(_connectionString)
        {
            InitialCatalog = $"MissingWebhookDb_{Guid.NewGuid():N}",
            ConnectTimeout = 3
        };

        await using var db = CreateContext(builder.ConnectionString);
        var repository = new PaymentWebhookEventRepository(db);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => repository.EnqueueIfNewAsync(CreateEvent($"db-failure-{Guid.NewGuid():N}")));

        var sqlException = FindSqlException(exception);
        Assert.NotNull(sqlException);
        Assert.Equal(4060, sqlException.Number);
    }

    private static SqlException? FindSqlException(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is SqlException sqlException)
                return sqlException;
        }

        return null;
    }

    private static ApplicationDbContext CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString)
            .EnableDetailedErrors()
            .Options;

        return new ApplicationDbContext(options);
    }

    private static PaymentWebhookEvent CreateEvent(string providerEventId) => new()
    {
        Provider = "PayPal",
        ProviderEventId = providerEventId,
        EventType = "PAYMENT.CAPTURE.COMPLETED",
        ProviderResourceId = $"capture-{Guid.NewGuid():N}",
        Payload = "{}",
        Status = "Pending",
        ReceivedAtUtc = DateTime.UtcNow,
        NextAttemptAtUtc = DateTime.UtcNow
    };
}
