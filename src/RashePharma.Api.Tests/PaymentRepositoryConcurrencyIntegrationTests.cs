using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;
using RashePharma.Infrastructure.Repositories;
using Xunit;

namespace RashePharma.Api.Tests;

/// <summary>
/// Verifies the payment completion compare-and-set against SQL Server rather
/// than relying on a mocked repository. Uses only the dedicated integration DB.
/// </summary>
[Collection("Database integration")]
public sealed class PaymentRepositoryConcurrencyIntegrationTests
{
    private const string RequiredDatabase = "RashePharmaDb_IntegrationTests";

    private static string GetConnectionString()
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Set ConnectionStrings__DefaultConnection before running SQL Server integration tests.");
        }

        var builder = new DbConnectionStringBuilder
        {
            ConnectionString = connectionString
        };

        var database = builder.ContainsKey("Database")
            ? builder["Database"]?.ToString()
            : builder.ContainsKey("Initial Catalog")
                ? builder["Initial Catalog"]?.ToString()
                : null;

        if (!string.Equals(database, RequiredDatabase, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Payment concurrency integration tests may run only against {RequiredDatabase}. Current database: {database}");
        }

        return connectionString;
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(GetConnectionString())
            .Options;

        return new ApplicationDbContext(options);
    }

    [Fact]
    public async Task TryMarkCompletedAsync_WhenTwoRequestsRace_OnlyOneWinsAndPersistsCapture()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var role = new Role { Name = $"PaymentConcurrency-{suffix}" };
        var user = new User
        {
            FirstName = "Payment",
            LastName = "Integration",
            Email = $"payment-concurrency-{suffix}@example.test",
            PasswordHash = "integration-test-only",
            Role = role
        };
        var order = new Order
        {
            User = user,
            OrderNumber = $"RP-TEST-{suffix}",
            TotalAmount = 125.50m,
            Currency = "USD",
            Status = "Approved",
            ShippingAddressLine1 = "Integration test",
            ShippingCity = "Test City",
            ShippingPostalCode = "00000",
            ShippingCountry = "US"
        };
        var payment = new Payment
        {
            Order = order,
            Amount = 125.50m,
            Currency = "USD",
            Status = "Pending",
            PaymentMethod = "PayPal"
        };

        var paymentId = 0;
        var orderId = 0;
        var userId = 0;
        var roleId = 0;

        try
        {
            await using (var seedContext = CreateContext())
            {
                seedContext.Roles.Add(role);
                seedContext.Users.Add(user);
                seedContext.Orders.Add(order);
                seedContext.Payments.Add(payment);
                await seedContext.SaveChangesAsync();

                paymentId = payment.Id;
                orderId = order.Id;
                userId = user.Id;
                roleId = role.Id;
            }

            using var start = new ManualResetEventSlim(false);

            async Task<bool> CompleteAsync(string captureId)
            {
                await using var context = CreateContext();
                var repository = new PaymentRepository(context);

                start.Wait();

                return await repository.TryMarkCompletedAsync(
                    paymentId,
                    "PayPal",
                    captureId);
            }

            var first = Task.Run(() => CompleteAsync($"CAPTURE-A-{suffix}"));
            var second = Task.Run(() => CompleteAsync($"CAPTURE-B-{suffix}"));

            start.Set();

            var results = await Task.WhenAll(first, second);

            Assert.Single(results.Where(result => result));
            Assert.Single(results.Where(result => !result));

            await using var verificationContext = CreateContext();
            var persistedPayment = await verificationContext.Payments
                .AsNoTracking()
                .SingleAsync(item => item.Id == paymentId);

            Assert.Equal("Completed", persistedPayment.Status);
            Assert.Contains(
                persistedPayment.PayPalCaptureId,
                new[] { $"CAPTURE-A-{suffix}", $"CAPTURE-B-{suffix}" });
            Assert.NotNull(persistedPayment.UpdatedAt);
        }
        finally
        {
            // Cleanup by IDs only; never delete unrelated integration data.
            await using var cleanupContext = CreateContext();

            if (paymentId > 0)
            {
                await cleanupContext.Payments
                    .Where(item => item.Id == paymentId)
                    .ExecuteDeleteAsync();
            }

            if (orderId > 0)
            {
                await cleanupContext.Orders
                    .Where(item => item.Id == orderId)
                    .ExecuteDeleteAsync();
            }

            if (userId > 0)
            {
                await cleanupContext.Users
                    .Where(item => item.Id == userId)
                    .ExecuteDeleteAsync();
            }

            if (roleId > 0)
            {
                await cleanupContext.Roles
                    .Where(item => item.Id == roleId)
                    .ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task TryMarkCompletedAsync_WhenAlreadyCompleted_ReturnsFalseAndPreservesOriginalCapture()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var role = new Role { Name = $"PaymentDuplicate-{suffix}" };
        var user = new User
        {
            FirstName = "Payment",
            LastName = "Duplicate",
            Email = $"payment-duplicate-{suffix}@example.test",
            PasswordHash = "integration-test-only",
            Role = role
        };
        var order = new Order
        {
            User = user,
            OrderNumber = $"RP-DUP-{suffix}",
            TotalAmount = 75m,
            Currency = "USD",
            Status = "Approved",
            ShippingAddressLine1 = "Integration test",
            ShippingCity = "Test City",
            ShippingPostalCode = "00000",
            ShippingCountry = "US"
        };
        var payment = new Payment
        {
            Order = order,
            Amount = 75m,
            Currency = "USD",
            Status = "Pending",
            PaymentMethod = "PayPal"
        };

        var paymentId = 0;
        var orderId = 0;
        var userId = 0;
        var roleId = 0;

        try
        {
            await using (var seedContext = CreateContext())
            {
                seedContext.Roles.Add(role);
                seedContext.Users.Add(user);
                seedContext.Orders.Add(order);
                seedContext.Payments.Add(payment);
                await seedContext.SaveChangesAsync();

                paymentId = payment.Id;
                orderId = order.Id;
                userId = user.Id;
                roleId = role.Id;
            }

            await using (var firstContext = CreateContext())
            {
                var firstRepository = new PaymentRepository(firstContext);
                Assert.True(await firstRepository.TryMarkCompletedAsync(
                    paymentId, "PayPal", $"CAPTURE-ORIGINAL-{suffix}"));
            }

            await using (var duplicateContext = CreateContext())
            {
                var duplicateRepository = new PaymentRepository(duplicateContext);
                Assert.False(await duplicateRepository.TryMarkCompletedAsync(
                    paymentId, "PayPal", $"CAPTURE-DUPLICATE-{suffix}"));
            }

            await using var verificationContext = CreateContext();
            var persistedPayment = await verificationContext.Payments
                .AsNoTracking()
                .SingleAsync(item => item.Id == paymentId);

            Assert.Equal("Completed", persistedPayment.Status);
            Assert.Equal($"CAPTURE-ORIGINAL-{suffix}", persistedPayment.PayPalCaptureId);
        }
        finally
        {
            await using var cleanupContext = CreateContext();

            if (paymentId > 0)
                await cleanupContext.Payments.Where(item => item.Id == paymentId).ExecuteDeleteAsync();
            if (orderId > 0)
                await cleanupContext.Orders.Where(item => item.Id == orderId).ExecuteDeleteAsync();
            if (userId > 0)
                await cleanupContext.Users.Where(item => item.Id == userId).ExecuteDeleteAsync();
            if (roleId > 0)
                await cleanupContext.Roles.Where(item => item.Id == roleId).ExecuteDeleteAsync();
        }
    }
}
