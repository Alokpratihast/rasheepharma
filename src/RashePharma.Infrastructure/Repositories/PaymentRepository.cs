using Microsoft.EntityFrameworkCore;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;

namespace RashePharma.Infrastructure.Repositories;

public class PaymentRepository : IPaymentRepository
{
    private readonly ApplicationDbContext _context;

    public PaymentRepository(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(Payment payment)
    {
        await _context.Payments.AddAsync(payment);
    }

    public async Task<Payment?> GetByIdAsync(int id)
    {
        return await _context.Payments
            .Include(p => p.Order)
            .FirstOrDefaultAsync(p => p.Id == id);
    }

    public async Task<Payment?> GetByPayPalOrderIdAsync(string payPalOrderId)
    {
        return await _context.Payments
            .Include(payment => payment.Order)
                .ThenInclude(order => order.Items)
            .FirstOrDefaultAsync(payment => payment.PayPalOrderId == payPalOrderId);
    }

public async Task<Payment?> GetByCheckoutIdempotencyKeyAsync(
    string checkoutIdempotencyKey)
{
    return await _context.Payments
        .Include(p => p.Order)
        .FirstOrDefaultAsync(
            p => p.CheckoutIdempotencyKey == checkoutIdempotencyKey);
}

    public async Task UpdateAsync(Payment payment)
    {
        _context.Payments.Update(payment);

        await Task.CompletedTask;
    }

    public async Task<bool> TryMarkCompletedAsync(
        int paymentId,
        string paymentMethod,
        string providerReferenceId,
        string? providerCustomerId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paymentMethod);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerReferenceId);

        var now = DateTime.UtcNow;
        var query = _context.Payments.Where(p =>
            p.Id == paymentId &&
            p.PaymentMethod == paymentMethod);

        if (string.Equals(paymentMethod, "PayPal", StringComparison.OrdinalIgnoreCase))
        {
            return await query
                .Where(p => p.Status == "Pending" || p.Status == "Failed")
                .ExecuteUpdateAsync(setters => setters
                .SetProperty(p => p.Status, "Completed")
                .SetProperty(p => p.PayPalCaptureId, providerReferenceId)
                .SetProperty(p => p.UpdatedAt, now), cancellationToken) == 1;
        }

        if (string.Equals(paymentMethod, "Stripe", StringComparison.OrdinalIgnoreCase))
        {
            // A provider-confirmed success may arrive after an expired/failed
            // notification was delivered out of order. The verified session ID
            // and provider payment intent are checked by the service before CAS.
            return await query
                .Where(p => p.Status == "Pending" || p.Status == "Failed" || p.Status == "Cancelled")
                .ExecuteUpdateAsync(setters => setters
                .SetProperty(p => p.Status, "Completed")
                .SetProperty(p => p.StripePaymentIntentId, providerReferenceId)
                .SetProperty(p => p.StripeCustomerId, providerCustomerId)
                .SetProperty(p => p.UpdatedAt, now), cancellationToken) == 1;
        }

        throw new NotSupportedException($"Payment provider '{paymentMethod}' is not supported.");
    }

    public async Task<bool> TryUpdateStripeStatusAsync(
        int paymentId,
        string stripeSessionId,
        string status,
        string failureReason,
        CancellationToken cancellationToken = default)
    {
        if (status is not ("Failed" or "Cancelled"))
            throw new ArgumentOutOfRangeException(nameof(status));

        var now = DateTime.UtcNow;
        var affected = await _context.Payments
            .Where(p => p.Id == paymentId &&
                        p.PaymentMethod == "Stripe" &&
                        p.StripeSessionId == stripeSessionId &&
                        (p.Status == "Pending" || p.Status == "Failed"))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(p => p.Status, status)
                .SetProperty(p => p.FailureReason, failureReason)
                .SetProperty(p => p.UpdatedAt, now), cancellationToken);

        return affected == 1;
    }

    public async Task<Payment?> GetActiveCheckoutByOrderIdAsync(
    int orderId)
{
    return await _context.Payments
        .Include(p => p.Order)
        .Where(p =>
            p.OrderId == orderId &&
            (p.Status == "Pending" || p.Status == "Failed"))
        .OrderByDescending(p => p.CreatedAt)
        .FirstOrDefaultAsync();
}
}
