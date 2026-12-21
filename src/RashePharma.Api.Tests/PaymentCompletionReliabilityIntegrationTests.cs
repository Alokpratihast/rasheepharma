using Microsoft.EntityFrameworkCore;
using Moq;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;
using RashePharma.Infrastructure.Repositories;
using Xunit;

namespace RashePharma.Api.Tests;

[Collection("Database integration")]
public sealed class PaymentCompletionReliabilityIntegrationTests
{
    private const string RequiredDatabase = "RashePharmaDb_IntegrationTests";

    private static string GetConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Set ConnectionStrings__DefaultConnection before running SQL Server integration tests.");

        var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        var database = builder.ContainsKey("Database")
            ? builder["Database"]?.ToString()
            : builder.ContainsKey("Initial Catalog")
                ? builder["Initial Catalog"]?.ToString()
                : null;

        if (!string.Equals(database, RequiredDatabase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Payment completion integration tests may run only against {RequiredDatabase}. Current database: {database}");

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
    public async Task ConcurrentProviderCaptures_CommitPaymentOrderHistoryAndInvoiceExactlyOnce()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var role = new Role { Name = $"PaymentReliabilityTestRole_{suffix}" };
        var user = new User
        {
            FirstName = "Payment",
            LastName = "Reliability",
            Email = $"payment-reliability-{suffix}@example.test",
            PasswordHash = "integration-test-only",
            Role = role,
            IsActive = true
        };
        var order = new Order
        {
            User = user,
            OrderNumber = $"RP-TEST-{suffix}",
            TotalAmount = 250m,
            Currency = "USD",
            Status = "Approved",
            ShippingAddressLine1 = "Integration Test",
            ShippingCity = "Test City",
            ShippingPostalCode = "00000",
            ShippingCountry = "US"
        };
        var payment = new Payment
        {
            Order = order,
            Amount = 250m,
            Currency = "USD",
            Status = "Pending",
            PaymentMethod = "PayPal",
            CheckoutIdempotencyKey = suffix,
            CreatedAt = DateTime.UtcNow
        };

        var orderId = 0;
        var userId = 0;
        var roleId = 0;

        try
        {
            await using (var seed = CreateContext())
            {
                seed.Roles.Add(role);
                seed.Users.Add(user);
                seed.Orders.Add(order);
                seed.Payments.Add(payment);
                await seed.SaveChangesAsync();
                orderId = order.Id;
                userId = user.Id;
                roleId = role.Id;
            }

            async Task CompleteCaptureAsync(string captureId)
            {
                await using var context = CreateContext();
                var paymentRepository = new PaymentRepository(context);
                var orderRepository = new OrderRepository(context);
                var loadedPayment = await paymentRepository.GetByIdAsync(payment.Id)
                    ?? throw new InvalidOperationException("Seeded payment was not found.");
                var loadedOrder = await orderRepository.GetByIdAsync(orderId)
                    ?? throw new InvalidOperationException("Seeded order was not found.");

                var emailService = new Mock<IEmailNotificationService>();
                emailService.Setup(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()))
                    .ReturnsAsync(0);

                var completionService = new PaymentCompletionService(
                    paymentRepository,
                    orderRepository,
                    new EmailNotificationRepository(context),
                    new UnitOfWork(context),
                    emailService.Object);

                await completionService.CompleteAsync(
                    loadedPayment, loadedOrder, "PayPal", captureId);
            }

            await Task.WhenAll(
                CompleteCaptureAsync($"CAPTURE-A-{suffix}"),
                CompleteCaptureAsync($"CAPTURE-B-{suffix}"));

            await using var verify = CreateContext();
            var persistedPayment = await verify.Payments.AsNoTracking()
                .SingleAsync(x => x.Id == payment.Id);
            var historyCount = await verify.OrderStatusHistories
                .CountAsync(x => x.OrderId == orderId && x.Status == "Paid");
            var invoiceCount = await verify.EmailNotifications
                .CountAsync(x => x.OrderId == orderId && x.Type == "OrderInvoice");

            Assert.Equal("Completed", persistedPayment.Status);
            Assert.Equal("Paid", (await verify.Orders.AsNoTracking().SingleAsync(x => x.Id == orderId)).Status);
            Assert.Equal(1, historyCount);
            Assert.Equal(1, invoiceCount);
        }
        finally
        {
            await using var cleanup = CreateContext();
            if (orderId > 0)
            {
                await cleanup.EmailNotifications.Where(x => x.OrderId == orderId).ExecuteDeleteAsync();
                await cleanup.Payments.Where(x => x.OrderId == orderId).ExecuteDeleteAsync();
                await cleanup.Orders.Where(x => x.Id == orderId).ExecuteDeleteAsync();
            }
            if (userId > 0)
                await cleanup.Users.Where(x => x.Id == userId).ExecuteDeleteAsync();
            if (roleId > 0)
                await cleanup.Roles.Where(x => x.Id == roleId).ExecuteDeleteAsync();
        }
    }
}
