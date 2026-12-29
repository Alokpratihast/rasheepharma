using RashePharma.Domain.Entities;

namespace RashePharma.Application.Interfaces.Services;

/// <summary>
/// Provider-specific webhook handler. Register one implementation per supported
/// payment provider; the durable inbox dispatcher discovers handlers through DI.
/// </summary>
public interface IPaymentProviderWebhookProcessor
{
    string ProviderName { get; }

    Task ProcessAsync(
        PaymentWebhookEvent webhookEvent,
        CancellationToken cancellationToken = default);
}
