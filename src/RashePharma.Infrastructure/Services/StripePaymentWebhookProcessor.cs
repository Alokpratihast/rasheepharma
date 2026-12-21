using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Infrastructure.Services;

public sealed class StripePaymentWebhookProcessor : IPaymentWebhookProcessor
{
    private readonly IPaymentService _paymentService;

    public StripePaymentWebhookProcessor(IPaymentService paymentService) =>
        _paymentService = paymentService;

    public Task ProcessAsync(PaymentWebhookEvent webhookEvent, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(webhookEvent.Provider, "Stripe", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Payment provider '{webhookEvent.Provider}' is not supported by the Stripe processor.");

        return _paymentService.ProcessVerifiedWebhookAsync(webhookEvent.Payload, cancellationToken);
    }
}
