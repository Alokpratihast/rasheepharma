using RashePharma.Domain.Entities;

namespace RashePharma.Application.Interfaces.Repositories;

public interface IPaymentRepository
{
    Task AddAsync(Payment payment);

    Task<Payment?> GetByIdAsync(int id);

    Task<Payment?> GetByPayPalOrderIdAsync(string payPalOrderId);

    Task<Payment?> GetByCheckoutIdempotencyKeyAsync(
        string checkoutIdempotencyKey);

    Task<Payment?> GetActiveCheckoutByOrderIdAsync(int orderId);

    Task UpdateAsync(Payment payment);

    Task<bool> TryMarkCompletedAsync(int paymentId, string paymentMethod, string providerReferenceId, string? providerCustomerId = null, CancellationToken cancellationToken = default);

    Task<bool> TryUpdateStripeStatusAsync(int paymentId, string stripeSessionId, string status, string failureReason, CancellationToken cancellationToken = default);
}
