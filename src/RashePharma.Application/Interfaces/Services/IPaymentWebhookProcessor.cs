using RashePharma.Domain.Entities;

namespace RashePharma.Application.Interfaces.Services;

public interface IPaymentWebhookProcessor
{
    Task ProcessAsync(PaymentWebhookEvent webhookEvent, CancellationToken cancellationToken = default);
}
