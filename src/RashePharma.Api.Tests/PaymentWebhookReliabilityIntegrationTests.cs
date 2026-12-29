using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;
using RashePharma.Infrastructure.Repositories;
using Xunit;

namespace RashePharma.Api.Tests;

[Collection("Database integration")]
public sealed class PaymentWebhookReliabilityIntegrationTests
{
    private const string RequiredDatabase = "RashePharmaDb_IntegrationTests";

    private static string GetConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Set ConnectionStrings__DefaultConnection before running SQL Server integration tests.");

        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var database = builder.ContainsKey("Database")
            ? builder["Database"]?.ToString()
            : builder.ContainsKey("Initial Catalog")
                ? builder["Initial Catalog"]?.ToString()
                : null;

        if (!string.Equals(database, RequiredDatabase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Payment webhook integration tests may run only against {RequiredDatabase}. Current database: {database}");

        return connectionString;
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(GetConnectionString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static PaymentWebhookEvent NewEvent(string eventId) => new()
    {
        Provider = "PayPal",
        ProviderEventId = eventId,
        EventType = "PAYMENT.CAPTURE.COMPLETED",
        ProviderResourceId = $"PAYPAL-ORDER-{eventId}",
        Payload = "{}",
        Status = "Pending",
        AttemptCount = 0,
        ReceivedAtUtc = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
        NextAttemptAtUtc = DateTime.UtcNow
    };

    private static async Task ResetClaimableEventsAsync()
    {
        // This suite uses a dedicated integration database. Old inbox rows from
        // previous test runs must not compete with the event each test seeds.
        await using var context = CreateContext();
        await context.PaymentWebhookEvents
            .Where(x => x.Status == "Pending" ||
                        x.Status == "Retry" ||
                        x.Status == "Processing")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "Processed")
                .SetProperty(x => x.ProcessingStartedAtUtc, (DateTime?)null)
                .SetProperty(x => x.LeaseToken, (Guid?)null));
    }

    [Fact]
    public async Task EnqueueIfNewAsync_DuplicateProviderEvent_IsStoredOnlyOnce()
    {
        var eventId = $"evt_{Guid.NewGuid():N}";
        long rowId = 0;

        try
        {
            await using (var firstContext = CreateContext())
            {
                var repository = new PaymentWebhookEventRepository(firstContext);
                Assert.True(await repository.EnqueueIfNewAsync(NewEvent(eventId)));
            }

            await using (var duplicateContext = CreateContext())
            {
                var repository = new PaymentWebhookEventRepository(duplicateContext);
                Assert.False(await repository.EnqueueIfNewAsync(NewEvent(eventId)));
            }

            await using var verifyContext = CreateContext();
            var rows = await verifyContext.PaymentWebhookEvents
                .AsNoTracking()
                .Where(x => x.Provider == "PayPal" && x.ProviderEventId == eventId)
                .ToListAsync();

            Assert.Single(rows);
            rowId = rows[0].Id;
        }
        finally
        {
            if (rowId > 0)
            {
                await using var cleanup = CreateContext();
                await cleanup.PaymentWebhookEvents.Where(x => x.Id == rowId).ExecuteDeleteAsync();
            }
            else
            {
                await using var cleanup = CreateContext();
                await cleanup.PaymentWebhookEvents
                    .Where(x => x.Provider == "PayPal" && x.ProviderEventId == eventId)
                    .ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task EnqueueIfNewAsync_ConcurrentDuplicateDeliveries_CreateOnlyOneInboxRow()
    {
        var eventId = $"evt_{Guid.NewGuid():N}";
        long rowId = 0;

        try
        {
            async Task<bool> EnqueueAsync()
            {
                await using var context = CreateContext();
                var repository = new PaymentWebhookEventRepository(context);
                return await repository.EnqueueIfNewAsync(NewEvent(eventId));
            }

            var results = await Task.WhenAll(EnqueueAsync(), EnqueueAsync());

            Assert.Single(results.Where(inserted => inserted));
            Assert.Single(results.Where(inserted => !inserted));

            await using var verifyContext = CreateContext();
            var rows = await verifyContext.PaymentWebhookEvents
                .AsNoTracking()
                .Where(x => x.Provider == "PayPal" && x.ProviderEventId == eventId)
                .ToListAsync();

            var persisted = Assert.Single(rows);
            Assert.Equal("Pending", persisted.Status);
            rowId = persisted.Id;
        }
        finally
        {
            await using var cleanup = CreateContext();
            if (rowId > 0)
            {
                await cleanup.PaymentWebhookEvents
                    .Where(x => x.Id == rowId)
                    .ExecuteDeleteAsync();
            }
            else
            {
                await cleanup.PaymentWebhookEvents
                    .Where(x => x.Provider == "PayPal" && x.ProviderEventId == eventId)
                    .ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task ClaimBatchAsync_TwoWorkersRace_OnlyOneClaimsTheEvent()
    {
        await ResetClaimableEventsAsync();
        var eventId = $"evt_{Guid.NewGuid():N}";
        long rowId = 0;

        try
        {
            await using (var seed = CreateContext())
            {
                var item = NewEvent(eventId);
                seed.PaymentWebhookEvents.Add(item);
                await seed.SaveChangesAsync();
                rowId = item.Id;
            }

            async Task<IReadOnlyList<PaymentWebhookEvent>> ClaimAsync()
            {
                await using var context = CreateContext();
                return await new PaymentWebhookEventRepository(context).ClaimBatchAsync(1);
            }

            var claims = await Task.WhenAll(ClaimAsync(), ClaimAsync());

            Assert.Equal(1, claims.Sum(x => x.Count));
            var claimed = Assert.Single(claims.SelectMany(x => x));
            Assert.Equal("Processing", claimed.Status);
            Assert.NotNull(claimed.LeaseToken);
            Assert.Equal(1, claimed.AttemptCount);
        }
        finally
        {
            if (rowId > 0)
            {
                await using var cleanup = CreateContext();
                await cleanup.PaymentWebhookEvents.Where(x => x.Id == rowId).ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task ClaimBatchAsync_ReclaimsExpiredLease_AndRejectsStaleWorkerCompletion()
    {
        await ResetClaimableEventsAsync();
        var eventId = $"evt_{Guid.NewGuid():N}";
        long rowId = 0;

        try
        {
            await using (var seed = CreateContext())
            {
                var item = NewEvent(eventId);
                seed.PaymentWebhookEvents.Add(item);
                await seed.SaveChangesAsync();
                rowId = item.Id;
            }

            Guid firstLease;
            await using (var firstWorker = CreateContext())
            {
                var claimed = Assert.Single(
                    await new PaymentWebhookEventRepository(firstWorker).ClaimBatchAsync(1));
                firstLease = Assert.IsType<Guid>(claimed.LeaseToken);
            }

            await using (var expireLease = CreateContext())
            {
                await expireLease.PaymentWebhookEvents
                    .Where(x => x.Id == rowId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.ProcessingStartedAtUtc, DateTime.UtcNow.AddMinutes(-10)));
            }

            Guid secondLease;
            await using (var secondWorker = CreateContext())
            {
                var claimed = Assert.Single(
                    await new PaymentWebhookEventRepository(secondWorker).ClaimBatchAsync(1));
                secondLease = Assert.IsType<Guid>(claimed.LeaseToken);
            }

            Assert.NotEqual(firstLease, secondLease);

            await using (var staleWorker = CreateContext())
            {
                var repository = new PaymentWebhookEventRepository(staleWorker);
                Assert.False(await repository.MarkProcessedAsync(rowId, firstLease));
            }

            await using (var currentWorker = CreateContext())
            {
                var repository = new PaymentWebhookEventRepository(currentWorker);
                Assert.True(await repository.MarkProcessedAsync(rowId, secondLease));
            }
        }
        finally
        {
            if (rowId > 0)
            {
                await using var cleanup = CreateContext();
                await cleanup.PaymentWebhookEvents.Where(x => x.Id == rowId).ExecuteDeleteAsync();
            }
        }
    }
    [Fact]
    public async Task ClaimBatchAsync_ExpiredFinalAttempt_IsMovedToDeadLetter()
    {
        await ResetClaimableEventsAsync();
        var eventId = $"evt_{Guid.NewGuid():N}";
        long rowId = 0;

        try
        {
            await using (var seed = CreateContext())
            {
                var item = NewEvent(eventId);
                item.Status = "Processing";
                item.AttemptCount = 8;
                item.ProcessingStartedAtUtc = DateTime.UtcNow.AddMinutes(-10);
                item.LeaseToken = Guid.NewGuid();
                seed.PaymentWebhookEvents.Add(item);
                await seed.SaveChangesAsync();
                rowId = item.Id;
            }

            await using (var worker = CreateContext())
            {
                var claimed = await new PaymentWebhookEventRepository(worker).ClaimBatchAsync(1);
                Assert.Empty(claimed);
            }

            await using var verify = CreateContext();
            var persisted = await verify.PaymentWebhookEvents.AsNoTracking()
                .SingleAsync(x => x.Id == rowId);
            Assert.Equal("DeadLetter", persisted.Status);
            Assert.Null(persisted.LeaseToken);
            Assert.Null(persisted.ProcessingStartedAtUtc);
        }
        finally
        {
            if (rowId > 0)
            {
                await using var cleanup = CreateContext();
                await cleanup.PaymentWebhookEvents.Where(x => x.Id == rowId).ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task MarkFailedAsync_NonTerminalFailure_IsRetryableAndCanBeReclaimed()
    {
        await ResetClaimableEventsAsync();
        var eventId = $"evt_{Guid.NewGuid():N}";
        long rowId = 0;

        try
        {
            await using (var seed = CreateContext())
            {
                var item = NewEvent(eventId);
                seed.PaymentWebhookEvents.Add(item);
                await seed.SaveChangesAsync();
                rowId = item.Id;
            }

            Guid firstLease;
            await using (var worker = CreateContext())
            {
                var claimed = Assert.Single(
                    await new PaymentWebhookEventRepository(worker).ClaimBatchAsync(1));
                firstLease = Assert.IsType<Guid>(claimed.LeaseToken);
            }

            await using (var failingWorker = CreateContext())
            {
                var repository = new PaymentWebhookEventRepository(failingWorker);
                Assert.True(await repository.MarkFailedAsync(
                    rowId,
                    firstLease,
                    "Simulated transient provider/database failure",
                    DateTime.UtcNow.AddMinutes(5),
                    terminal: false));
            }

            await using (var verifyRetry = CreateContext())
            {
                var persisted = await verifyRetry.PaymentWebhookEvents.AsNoTracking()
                    .SingleAsync(x => x.Id == rowId);
                Assert.Equal("Retry", persisted.Status);
                Assert.Equal(1, persisted.AttemptCount);
                Assert.Null(persisted.LeaseToken);
                Assert.Contains("transient", persisted.LastError);
            }

            await using (var makeDue = CreateContext())
            {
                await makeDue.PaymentWebhookEvents
                    .Where(x => x.Id == rowId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.NextAttemptAtUtc, DateTime.UtcNow.AddSeconds(-1)));
            }

            await using (var recoveredWorker = CreateContext())
            {
                var reclaimed = Assert.Single(
                    await new PaymentWebhookEventRepository(recoveredWorker).ClaimBatchAsync(1));
                Assert.Equal(rowId, reclaimed.Id);
                Assert.Equal(2, reclaimed.AttemptCount);
                Assert.NotEqual(firstLease, reclaimed.LeaseToken);
            }
        }
        finally
        {
            if (rowId > 0)
            {
                await using var cleanup = CreateContext();
                await cleanup.PaymentWebhookEvents.Where(x => x.Id == rowId).ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task RenewLeaseAsync_ExtendsCurrentLease_AndRejectsStaleOwner()
    {
        await ResetClaimableEventsAsync();
        var eventId = $"evt_{Guid.NewGuid():N}";
        long rowId = 0;

        try
        {
            await using (var seed = CreateContext())
            {
                var item = NewEvent(eventId);
                seed.PaymentWebhookEvents.Add(item);
                await seed.SaveChangesAsync();
                rowId = item.Id;
            }

            Guid currentLease;
            await using (var claimant = CreateContext())
            {
                var claimed = Assert.Single(
                    await new PaymentWebhookEventRepository(claimant).ClaimBatchAsync(1));
                currentLease = Assert.IsType<Guid>(claimed.LeaseToken);
            }

            var expiredHeartbeat = DateTime.UtcNow.AddMinutes(-4);
            await using (var ageLease = CreateContext())
            {
                await ageLease.PaymentWebhookEvents
                    .Where(x => x.Id == rowId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.ProcessingStartedAtUtc, expiredHeartbeat));
            }

            await using (var heartbeat = CreateContext())
            {
                var repository = new PaymentWebhookEventRepository(heartbeat);
                Assert.False(await repository.RenewLeaseAsync(rowId, Guid.NewGuid()));
                Assert.True(await repository.RenewLeaseAsync(rowId, currentLease));
            }

            await using var verify = CreateContext();
            var persisted = await verify.PaymentWebhookEvents.AsNoTracking()
                .SingleAsync(x => x.Id == rowId);
            Assert.True(persisted.ProcessingStartedAtUtc > expiredHeartbeat);
            Assert.Equal(currentLease, persisted.LeaseToken);
            Assert.Equal("Processing", persisted.Status);
        }
        finally
        {
            if (rowId > 0)
            {
                await using var cleanup = CreateContext();
                await cleanup.PaymentWebhookEvents.Where(x => x.Id == rowId).ExecuteDeleteAsync();
            }
        }
    }

}
