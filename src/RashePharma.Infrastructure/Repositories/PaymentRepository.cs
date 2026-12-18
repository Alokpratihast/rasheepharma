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

    public async Task<Payment?> GetByStripeSessionIdAsync(
        string stripeSessionId)
    {
        return await _context.Payments
            .Include(p => p.Order)
            .FirstOrDefaultAsync(
                p => p.StripeSessionId == stripeSessionId);
    }

    public async Task<Payment?> GetByStripePaymentIntentIdAsync(
    string stripePaymentIntentId)
{
    return await _context.Payments
        .Include(p => p.Order)
        .FirstOrDefaultAsync(
            p => p.StripePaymentIntentId == stripePaymentIntentId);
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

    public async Task<bool> TryMarkCompletedAsync(int paymentId, string captureId, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var affected = await _context.Payments
            .Where(p => p.Id == paymentId &&
                        (p.Status == "Pending" || p.Status == "Failed"))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(p => p.Status, "Completed")
                .SetProperty(p => p.PaymentMethod, "PayPal")
                .SetProperty(p => p.PayPalCaptureId, captureId)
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
