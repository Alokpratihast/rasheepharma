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

public sealed class PayPalPaymentServiceReliabilityTests
{
    private const string WebhookJson = """
        { "id":"WH-EVENT-1", "event_type":"PAYMENT.CAPTURE.COMPLETED",
          "resource":{"id":"CAPTURE-1","supplementary_data":{"related_ids":{"order_id":"PAYPAL-ORDER-1"}}} }
        """;

    private static readonly IReadOnlyDictionary<string, string> ValidHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PAYPAL-AUTH-ALGO"] = "SHA256withRSA",
            ["PAYPAL-CERT-URL"] = "https://api.paypal.com/cert",
            ["PAYPAL-TRANSMISSION-ID"] = "transmission-1",
            ["PAYPAL-TRANSMISSION-SIG"] = "signature",
            ["PAYPAL-TRANSMISSION-TIME"] = "2026-12-21T10:00:00Z"
        };

    [Fact]
    public async Task HandleWebhookAsync_MissingSignatureHeaders_DoesNotCallPayPalOrEnqueue()
    {
        var fixture = new Fixture(_ => JsonResponse("""{"access_token":"token"}"""));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.HandleWebhookAsync(WebhookJson, new Dictionary<string, string>()));

        fixture.Handler.VerifyNoRequests();
        fixture.WebhookEvents.Verify(x => x.EnqueueIfNewAsync(
            It.IsAny<PaymentWebhookEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_InvalidSignature_DoesNotEnqueueEvent()
    {
        var fixture = new Fixture(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/oauth2/token", StringComparison.Ordinal)
                ? JsonResponse("""{"access_token":"token"}""")
                : JsonResponse("""{"verification_status":"FAILURE"}"""));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.HandleWebhookAsync(WebhookJson, ValidHeaders));

        fixture.WebhookEvents.Verify(x => x.EnqueueIfNewAsync(
            It.IsAny<PaymentWebhookEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleWebhookAsync_ValidSignature_EnqueuesPayPalEventWithProviderIdentity()
    {
        var fixture = new Fixture(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/oauth2/token", StringComparison.Ordinal)
                ? JsonResponse("""{"access_token":"token"}""")
                : JsonResponse("""{"verification_status":"SUCCESS"}"""));

        await fixture.Service.HandleWebhookAsync(WebhookJson, ValidHeaders);

        fixture.WebhookEvents.Verify(x => x.EnqueueIfNewAsync(
            It.Is<PaymentWebhookEvent>(item =>
                item.Provider == "PayPal" &&
                item.ProviderEventId == "WH-EVENT-1" &&
                item.EventType == "PAYMENT.CAPTURE.COMPLETED" &&
                item.ProviderResourceId == "PAYPAL-ORDER-1" &&
                item.Status == "Pending"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("249.99", "USD", "RP-ORDER-1", "RP-ORDER-1")]
    [InlineData("250.00", "EUR", "RP-ORDER-1", "RP-ORDER-1")]
    [InlineData("250.00", "USD", "WRONG-ORDER", "RP-ORDER-1")]
    [InlineData("250.00", "USD", "RP-ORDER-1", "WRONG-ORDER")]
    public async Task ProcessVerifiedWebhookAsync_MismatchedAmountCurrencyOrOrderReference_DoesNotComplete(
        string amount, string currency, string invoiceId, string referenceId)
    {
        var fixture = new Fixture(_ => JsonResponse("""{"access_token":"token"}"""));
        var orderJson = CompletedPayPalOrder(amount, currency, invoiceId, referenceId);
        fixture.Handler.Enqueue(JsonResponse("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(JsonResponse(orderJson));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.ProcessVerifiedWebhookAsync(WebhookJson));

        fixture.Completion.Verify(x => x.CompleteAsync(
            It.IsAny<Payment>(), It.IsAny<Order>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessVerifiedWebhookAsync_PaymentRecordCurrencyMismatch_DoesNotComplete()
    {
        var fixture = new Fixture(_ => JsonResponse("""{"access_token":"token"}"""));
        fixture.Payment.Currency = "EUR";
        fixture.Handler.Enqueue(JsonResponse("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(JsonResponse(CompletedPayPalOrder("250.00", "USD", "RP-ORDER-1", "RP-ORDER-1")));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.ProcessVerifiedWebhookAsync(WebhookJson));

        fixture.Completion.Verify(x => x.CompleteAsync(
            It.IsAny<Payment>(), It.IsAny<Order>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("")]
    public async Task ProcessVerifiedWebhookAsync_InvalidEnvironment_FailsBeforeCallingPayPal(string environment)
    {
        var fixture = new Fixture(_ => JsonResponse("""{"access_token":"token"}"""), environment);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.ProcessVerifiedWebhookAsync(WebhookJson));

        Assert.Contains("PayPal:Environment", error.Message);
        fixture.Handler.VerifyNoRequests();
        fixture.Completion.Verify(x => x.CompleteAsync(
            It.IsAny<Payment>(), It.IsAny<Order>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessVerifiedWebhookAsync_CancelledToken_StopsBeforeCallingPayPal()
    {
        var fixture = new Fixture(_ => JsonResponse("""{"access_token":"token"}"""));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Service.ProcessVerifiedWebhookAsync(WebhookJson, cancellation.Token));

        fixture.Handler.VerifyNoRequests();
        fixture.Completion.Verify(x => x.CompleteAsync(
            It.IsAny<Payment>(), It.IsAny<Order>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessVerifiedWebhookAsync_AlreadyCompletedPayment_RetriesPendingNotifications()
    {
        var fixture = new Fixture(_ => JsonResponse("""{"access_token":"token"}"""));
        fixture.Payment.Status = "Completed";

        await fixture.Service.ProcessVerifiedWebhookAsync(WebhookJson);

        fixture.Completion.Verify(
            x => x.ProcessPendingNotificationsAsync(It.IsAny<CancellationToken>()),
            Times.Once);
        fixture.Handler.VerifyNoRequests();
    }

    [Fact]
    public async Task ProcessVerifiedWebhookAsync_ValidCompletedCapture_CompletesMatchingPayment()
    {
        var fixture = new Fixture(_ => JsonResponse("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(JsonResponse("""{"access_token":"token"}"""));
        fixture.Handler.Enqueue(JsonResponse(CompletedPayPalOrder("250.00", "USD", "RP-ORDER-1", "RP-ORDER-1")));

        await fixture.Service.ProcessVerifiedWebhookAsync(WebhookJson);

        fixture.Completion.Verify(x => x.CompleteAsync(
            fixture.Payment,
            fixture.Order,
            "PayPal",
            "CAPTURE-1",
            null,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    private static string CompletedPayPalOrder(
        string amount, string currency, string invoiceId, string referenceId) => $$"""
        {
          "id":"PAYPAL-ORDER-1",
          "status":"COMPLETED",
          "purchase_units":[{
            "reference_id":"{{referenceId}}",
            "custom_id":"{{Fixture.PaymentId}}",
            "invoice_id":"{{invoiceId}}",
            "payments":{"captures":[{
              "id":"CAPTURE-1","status":"COMPLETED",
              "amount":{"currency_code":"{{currency}}","value":"{{amount}}"}
            }]}
          }]
        }
        """;

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class Fixture
    {
        public const int PaymentId = 71;
        public readonly Mock<IPaymentWebhookEventRepository> WebhookEvents = new();
        public readonly Mock<IPaymentCompletionService> Completion = new();
        public readonly Payment Payment;
        public readonly Order Order;
        public readonly RecordingHandler Handler;
        public readonly PayPalPaymentService Service;

        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> responseFactory, string environment = "Sandbox")
        {
            Order = new Order
            {
                Id = 42,
                UserId = 5,
                OrderNumber = "RP-ORDER-1",
                TotalAmount = 250m,
                Currency = "USD",
                Status = "Pending",
                Items = new List<OrderItem> { new() }
            };
            Payment = new Payment
            {
                Id = PaymentId,
                OrderId = Order.Id,
                Order = Order,
                Amount = 250m,
                Currency = "USD",
                Status = "Pending",
                PaymentMethod = "PayPal",
                PayPalOrderId = "PAYPAL-ORDER-1",
                CheckoutIdempotencyKey = "checkout-key"
            };
            var payments = new Mock<IPaymentRepository>();
            payments.Setup(x => x.GetByPayPalOrderIdAsync("PAYPAL-ORDER-1"))
                .ReturnsAsync(Payment);
            Handler = new RecordingHandler(responseFactory);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PayPal:ClientId"] = "test-client",
                    ["PayPal:ClientSecret"] = "test-secret",
                    ["PayPal:WebhookId"] = "webhook-id",
                    ["PayPal:Environment"] = environment
                }).Build();

            Service = new PayPalPaymentService(
                new HttpClient(Handler),
                configuration,
                Mock.Of<IOrderRepository>(),
                payments.Object,
                WebhookEvents.Object,
                Completion.Object,
                Mock.Of<IUnitOfWork>());
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new();
        private int _requestCount;

        public void Enqueue(HttpResponseMessage response) => _responses.Enqueue(response);

        public void VerifyNoRequests() => Assert.Equal(0, _requestCount);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            var response = _responses.Count > 0 ? _responses.Dequeue() : responseFactory(request);
            return Task.FromResult(response);
        }
    }
}
