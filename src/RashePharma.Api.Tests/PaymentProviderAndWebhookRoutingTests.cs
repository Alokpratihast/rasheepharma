using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Services;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class PaymentProviderAndWebhookRoutingTests
{
    [Fact]
    public void PaymentProviderResolver_ResolvesProviderCaseInsensitively()
    {
        var paypal = new FakePaymentProvider("PayPal");
        var resolver = new PaymentProviderResolver(new[] { paypal });

        Assert.Same(paypal, resolver.GetRequired("paypal"));
        Assert.Same(paypal, resolver.GetRequired("PAYPAL"));
    }

    [Fact]
    public void PaymentProviderResolver_ThrowsForUnknownProvider()
    {
        var resolver = new PaymentProviderResolver(
            new[] { new FakePaymentProvider("PayPal") });

        Assert.Throws<NotSupportedException>(
            () => resolver.GetRequired("Razorpay"));
    }

    [Fact]
    public void PaymentProviderResolver_RejectsDuplicateProviderRegistrations()
    {
        var providers = new IPaymentProvider[]
        {
            new FakePaymentProvider("PayPal"),
            new FakePaymentProvider("paypal")
        };

        Assert.Throws<InvalidOperationException>(
            () => new PaymentProviderResolver(providers));
    }

    [Fact]
    public void PaymentProviderResolver_RejectsBlankProviderName()
    {
        Assert.Throws<InvalidOperationException>(
            () => new PaymentProviderResolver(
                new[] { new FakePaymentProvider(" ") }));
    }

    [Fact]
    public async Task CompositeWebhookProcessor_RoutesProviderCaseInsensitively()
    {
        var paypal = new FakeWebhookProcessor("PayPal");
        var razorpay = new FakeWebhookProcessor("Razorpay");
        var dispatcher = new CompositePaymentWebhookProcessor(
            new IPaymentProviderWebhookProcessor[] { paypal, razorpay });
        var webhookEvent = new PaymentWebhookEvent { Provider = "pAyPaL" };

        await dispatcher.ProcessAsync(webhookEvent);

        Assert.Same(webhookEvent, paypal.LastEvent);
        Assert.Null(razorpay.LastEvent);
    }

    [Fact]
    public async Task CompositeWebhookProcessor_PropagatesCancellationToken()
    {
        var paypal = new FakeWebhookProcessor("PayPal");
        var dispatcher = new CompositePaymentWebhookProcessor(
            new[] { paypal });
        using var cancellation = new CancellationTokenSource();
        var webhookEvent = new PaymentWebhookEvent { Provider = "PayPal" };

        await dispatcher.ProcessAsync(webhookEvent, cancellation.Token);

        Assert.Equal(cancellation.Token, paypal.LastCancellationToken);
    }

    [Fact]
    public async Task CompositeWebhookProcessor_ThrowsForUnknownProvider()
    {
        var dispatcher = new CompositePaymentWebhookProcessor(
            new[] { new FakeWebhookProcessor("PayPal") });

        await Assert.ThrowsAsync<NotSupportedException>(
            () => dispatcher.ProcessAsync(
                new PaymentWebhookEvent { Provider = "Razorpay" }));
    }

    [Fact]
    public async Task CompositeWebhookProcessor_ThrowsWhenProviderIsMissing()
    {
        var dispatcher = new CompositePaymentWebhookProcessor(
            new[] { new FakeWebhookProcessor("PayPal") });

        await Assert.ThrowsAsync<NotSupportedException>(
            () => dispatcher.ProcessAsync(new PaymentWebhookEvent()));
    }

    [Fact]
    public void CompositeWebhookProcessor_RejectsDuplicateProviderRegistrations()
    {
        var processors = new IPaymentProviderWebhookProcessor[]
        {
            new FakeWebhookProcessor("PayPal"),
            new FakeWebhookProcessor("paypal")
        };

        Assert.Throws<InvalidOperationException>(
            () => new CompositePaymentWebhookProcessor(processors));
    }

    private sealed class FakePaymentProvider(string providerName) : IPaymentProvider
    {
        public string ProviderName { get; } = providerName;

        public Task<PaymentCheckoutResult> CreateCheckoutAsync(
            PaymentCheckoutRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PaymentCheckoutResult(
                "https://checkout.example.test", false, "ORDER-1"));

        public Task<PaymentCaptureResult> CaptureAsync(
            PaymentCaptureRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PaymentCaptureResult("ORDER-1", "Completed"));
    }

    private sealed class FakeWebhookProcessor(string providerName)
        : IPaymentProviderWebhookProcessor
    {
        public string ProviderName { get; } = providerName;
        public PaymentWebhookEvent? LastEvent { get; private set; }
        public CancellationToken LastCancellationToken { get; private set; }

        public Task ProcessAsync(
            PaymentWebhookEvent webhookEvent,
            CancellationToken cancellationToken = default)
        {
            LastEvent = webhookEvent;
            LastCancellationToken = cancellationToken;
            return Task.CompletedTask;
        }
    }
}
