using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Infrastructure.Services;

public sealed class PayPalPaymentWebhookProcessor : IPaymentProviderWebhookProcessor
{
    private readonly IPayPalPaymentService _payPalPaymentService;

    public PayPalPaymentWebhookProcessor(IPayPalPaymentService payPalPaymentService) =>
        _payPalPaymentService = payPalPaymentService;

    public string ProviderName => "PayPal";

    public Task ProcessAsync(
        PaymentWebhookEvent webhookEvent,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(webhookEvent.Provider, ProviderName, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException(
                $"Payment provider '{webhookEvent.Provider}' is not supported by this processor.");

        return _payPalPaymentService.ProcessVerifiedWebhookAsync(
            webhookEvent.Payload,
            cancellationToken);
    }
}
