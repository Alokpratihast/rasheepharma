using RashePharma.Domain.Entities;

namespace RashePharma.Application.Interfaces.Services;

/// <summary>
/// Coordinates the single local payment-completion transition and its transactional order side effects.
/// Provider-specific signature, capture, amount, currency, and order-reference validation stays in the provider service.
/// </summary>
public interface IPaymentCompletionService
{
    Task CompleteAsync(Payment payment, Order order, string paymentMethod, string providerReferenceId, string? providerCustomerId = null, CancellationToken cancellationToken = default);
    Task ProcessPendingNotificationsAsync(CancellationToken cancellationToken = default);
}
