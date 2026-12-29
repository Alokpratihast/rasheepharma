using System.Net;
using Microsoft.Extensions.Configuration;
using Moq;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class PayPalCheckoutRecoveryTests
{
    [Fact]
    public async Task CreateOrderAsync_WhenExistingOrderReturnsResourceNotFound_CreatesFreshCheckout()
    {
        var fixture = new Fixture();
        fixture.Handler.Enqueue(Json("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(Error(HttpStatusCode.NotFound, """{"name":"RESOURCE_NOT_FOUND","message":"Order not found"}"""));
        fixture.Handler.Enqueue(Json("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(Json("""
            {"id":"PAYPAL-ORDER-NEW","status":"CREATED",
             "links":[{"rel":"approve","href":"https://www.sandbox.paypal.com/checkoutnow?token=PAYPAL-ORDER-NEW"}]}
            """));

        var result = await fixture.Service.CreateOrderAsync(5, 42);

        Assert.Equal("PAYPAL-ORDER-NEW", fixture.Payment.PayPalOrderId);
        Assert.NotEqual("old-checkout-key", fixture.Payment.CheckoutIdempotencyKey);
        Assert.Equal(fixture.Payment.CheckoutIdempotencyKey, fixture.Handler.RequestIds.Last());
        Assert.NotNull(result);
        fixture.Payments.Verify(x => x.UpdateAsync(fixture.Payment), Times.AtLeastOnce);
        fixture.UnitOfWork.Verify(x => x.SaveChangesAsync(), Times.AtLeastOnce);
    }

    [Fact]
    public async Task CreateOrderAsync_WhenNotFoundIsNotResourceNotFound_PreservesExistingCheckout()
    {
        var fixture = new Fixture();
        fixture.Handler.Enqueue(Json("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(Error(HttpStatusCode.NotFound, """{"name":"PERMISSION_DENIED"}"""));

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            fixture.Service.CreateOrderAsync(5, 42));

        Assert.Equal("PAYPAL-ORDER-OLD", fixture.Payment.PayPalOrderId);
        Assert.Equal("old-checkout-key", fixture.Payment.CheckoutIdempotencyKey);
        fixture.Payments.Verify(x => x.UpdateAsync(It.IsAny<Payment>()), Times.Never);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"name":"INTERNAL_SERVER_ERROR"}""")]
    [InlineData(HttpStatusCode.Unauthorized, """{"name":"AUTHENTICATION_FAILURE"}""")]
    public async Task CreateOrderAsync_WhenExistingOrderLookupFailsForNonStaleReason_PreservesOrderId(
        HttpStatusCode statusCode, string body)
    {
        var fixture = new Fixture();
        fixture.Handler.Enqueue(Json("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(Error(statusCode, body));

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            fixture.Service.CreateOrderAsync(5, 42));

        Assert.Equal("PAYPAL-ORDER-OLD", fixture.Payment.PayPalOrderId);
        Assert.Equal("old-checkout-key", fixture.Payment.CheckoutIdempotencyKey);
        fixture.Payments.Verify(x => x.UpdateAsync(It.IsAny<Payment>()), Times.Never);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Error(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private sealed class Fixture
    {
        public readonly Payment Payment = new()
        {
            Id = 71, OrderId = 42, Amount = 250m, Currency = "USD",
            Status = "Pending", PaymentMethod = "PayPal",
            PayPalOrderId = "PAYPAL-ORDER-OLD",
            CheckoutIdempotencyKey = "old-checkout-key"
        };

        public readonly Order Order = new()
        {
            Id = 42, UserId = 5, OrderNumber = "RP-ORDER-1",
            TotalAmount = 250m, Currency = "USD", Status = "Pending",
            Items = new List<OrderItem> { new() }
        };

        public readonly Mock<IPaymentRepository> Payments = new();
        public readonly Mock<IUnitOfWork> UnitOfWork = new();
        public readonly QueueHandler Handler = new();
        public readonly PayPalPaymentService Service;

        public Fixture()
        {
            Payment.Order = Order;
            var orders = new Mock<IOrderRepository>();
            orders.Setup(x => x.GetByIdAsync(42)).ReturnsAsync(Order);
            Payments.Setup(x => x.GetActiveCheckoutByOrderIdAsync(42)).ReturnsAsync(Payment);
            UnitOfWork.Setup(x => x.SaveChangesAsync()).ReturnsAsync(1);

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PayPal:ClientId"] = "test-client",
                    ["PayPal:ClientSecret"] = "test-secret",
                    ["PayPal:Environment"] = "Sandbox",
                    ["Frontend:BaseUrl"] = "https://frontend.example"
                }).Build();

            Service = new PayPalPaymentService(
                new HttpClient(Handler), configuration, orders.Object, Payments.Object,
                Mock.Of<IPaymentWebhookEventRepository>(), Mock.Of<IPaymentCompletionService>(),
                UnitOfWork.Object);
        }
    }

    private sealed class QueueHandler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new();
        public List<string?> RequestIds { get; } = new();
        public void Enqueue(HttpResponseMessage response) => _responses.Enqueue(response);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestIds.Add(request.Headers.TryGetValues("PayPal-Request-Id", out var values)
                ? values.SingleOrDefault()
                : null);

            if (_responses.Count == 0)
                throw new InvalidOperationException($"Unexpected PayPal request: {request.Method} {request.RequestUri}");
            return Task.FromResult(_responses.Dequeue());
        }
    }
}
