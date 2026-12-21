using Microsoft.Extensions.Configuration;
using Moq;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class StripeWebhookProcessingTests
{
    private static readonly string PaidSessionPayload = """
    {
      "id": "evt_test_1",
      "type": "checkout.session.completed",
      "data": {
        "object": {
          "id": "cs_test_1",
          "payment_status": "paid",
          "currency": "usd",
          "amount_total": 25000,
          "payment_intent": "pi_test_1",
          "customer": "cus_test_1",
          "metadata": {
            "PaymentId": "17",
            "OrderId": "42",
            "OrderNumber": "RP-42"
          }
        }
      }
    }
    """;

    [Fact]
    public async Task ProcessVerifiedWebhookAsync_ValidPaidSession_UsesSharedCompletionService()
    {
        var payment = new Payment
        {
            Id = 17,
            OrderId = 42,
            Amount = 250m,
            Currency = "USD",
            Status = "Pending",
            PaymentMethod = "Stripe",
            StripeSessionId = "cs_test_1"
        };
        var order = new Order
        {
            Id = 42,
            OrderNumber = "RP-42",
            TotalAmount = 250m,
            Currency = "USD",
            Status = "Pending"
        };

        var payments = new Mock<IPaymentRepository>();
        payments.Setup(x => x.GetByIdAsync(17)).ReturnsAsync(payment);
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(42)).ReturnsAsync(order);
        var completion = new Mock<IPaymentCompletionService>();
        var service = CreateService(orders, payments, completion);

        await service.ProcessVerifiedWebhookAsync(PaidSessionPayload);

        completion.Verify(x => x.CompleteAsync(
            payment,
            order,
            "Stripe",
            "pi_test_1",
            "cus_test_1",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessVerifiedWebhookAsync_AmountMismatch_RejectsCompletion()
    {
        var payment = new Payment
        {
            Id = 17,
            OrderId = 42,
            Amount = 250m,
            Currency = "USD",
            Status = "Pending",
            PaymentMethod = "Stripe",
            StripeSessionId = "cs_test_1"
        };
        var order = new Order
        {
            Id = 42,
            OrderNumber = "RP-42",
            TotalAmount = 250m,
            Currency = "USD",
            Status = "Pending"
        };
        var payments = new Mock<IPaymentRepository>();
        payments.Setup(x => x.GetByIdAsync(17)).ReturnsAsync(payment);
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(42)).ReturnsAsync(order);
        var completion = new Mock<IPaymentCompletionService>();
        var service = CreateService(orders, payments, completion);
        var tamperedAmount = PaidSessionPayload.Replace("\"amount_total\": 25000", "\"amount_total\": 24999");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ProcessVerifiedWebhookAsync(tamperedAmount));

        completion.Verify(x => x.CompleteAsync(
            It.IsAny<Payment>(), It.IsAny<Order>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessVerifiedWebhookAsync_UnpaidDelayedSession_WaitsForAsyncSuccessEvent()
    {
        var payload = PaidSessionPayload
            .Replace("\"type\": \"checkout.session.completed\"", "\"type\": \"checkout.session.completed\"")
            .Replace("\"payment_status\": \"paid\"", "\"payment_status\": \"unpaid\"");

        var payments = new Mock<IPaymentRepository>();
        var orders = new Mock<IOrderRepository>();
        var completion = new Mock<IPaymentCompletionService>();
        var service = CreateService(orders, payments, completion);

        await service.ProcessVerifiedWebhookAsync(payload);

        payments.Verify(x => x.GetByIdAsync(It.IsAny<int>()), Times.Never);
        completion.Verify(x => x.CompleteAsync(
            It.IsAny<Payment>(), It.IsAny<Order>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static PaymentService CreateService(
        Mock<IOrderRepository> orders,
        Mock<IPaymentRepository> payments,
        Mock<IPaymentCompletionService> completion)
    {
        var inbox = new Mock<IPaymentWebhookEventRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();
        var configuration = new ConfigurationBuilder().Build();

        return new PaymentService(
            orders.Object,
            payments.Object,
            inbox.Object,
            completion.Object,
            unitOfWork.Object,
            configuration);
    }
}
