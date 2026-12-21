using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Infrastructure.Services;

/// <summary>Routes durable inbox events to their provider-specific processors.</summary>
public sealed class CompositePaymentWebhookProcessor : IPaymentWebhookProcessor
{
    private readonly PayPalPaymentWebhookProcessor _payPal;
    private readonly StripePaymentWebhookProcessor _stripe;

    public CompositePaymentWebhookProcessor(
        PayPalPaymentWebhookProcessor payPal,
        StripePaymentWebhookProcessor stripe)
    {
        _payPal = payPal;
        _stripe = stripe;
    }

    public Task ProcessAsync(PaymentWebhookEvent webhookEvent, CancellationToken cancellationToken = default)
    {
        return webhookEvent.Provider.ToUpperInvariant() switch
        {
            "PAYPAL" => _payPal.ProcessAsync(webhookEvent, cancellationToken),
            "STRIPE" => _stripe.ProcessAsync(webhookEvent, cancellationToken),
            _ => throw new NotSupportedException(
                $"Payment provider '{webhookEvent.Provider}' is not supported.")
        };
    }
}
