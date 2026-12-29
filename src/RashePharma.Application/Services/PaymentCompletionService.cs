using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Application.Services;

/// <summary>
/// Provider-independent, idempotent local payment completion coordinator.
/// All local side effects are committed in the same database transaction as the payment state transition.
/// </summary>
public sealed class PaymentCompletionService : IPaymentCompletionService
{
    private readonly IPaymentRepository _paymentRepository;
    private readonly IOrderRepository _orderRepository;
    private readonly IEmailNotificationRepository _emailNotificationRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IEmailNotificationService _emailNotificationService;

    public PaymentCompletionService(
        IPaymentRepository paymentRepository,
        IOrderRepository orderRepository,
        IEmailNotificationRepository emailNotificationRepository,
        IUnitOfWork unitOfWork,
        IEmailNotificationService emailNotificationService)
    {
        _paymentRepository = paymentRepository;
        _orderRepository = orderRepository;
        _emailNotificationRepository = emailNotificationRepository;
        _unitOfWork = unitOfWork;
        _emailNotificationService = emailNotificationService;
    }

    public async Task CompleteAsync(
        Payment payment,
        Order order,
        string paymentMethod,
        string providerReferenceId,
        string? providerCustomerId = null,
        CancellationToken cancellationToken = default)
    {
        if (payment.OrderId != order.Id)
            throw new InvalidOperationException("Payment does not belong to the supplied order.");

        if (string.IsNullOrWhiteSpace(paymentMethod))
            throw new InvalidOperationException("Payment provider is required.");

        if (string.IsNullOrWhiteSpace(providerReferenceId))
            throw new InvalidOperationException("Provider transaction reference is required.");

        if (string.Equals(payment.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "A cancelled payment attempt cannot complete an order; provider capture requires reconciliation.");

        if (string.Equals(payment.Status, "Completed", StringComparison.OrdinalIgnoreCase))
            return;

        await using var transaction = await _unitOfWork.BeginTransactionAsync();
        try
        {
            // The database compare-and-set is the concurrency boundary. Only the winner
            // creates order history and invoice notification in this transaction.
            var wonCompletion = await _paymentRepository.TryMarkCompletedAsync(
                payment.Id, paymentMethod, providerReferenceId, providerCustomerId, cancellationToken);

            if (!wonCompletion)
            {
                await transaction.CommitAsync();
                return;
            }

            order.Status = "Paid";
            order.UpdatedAt = DateTime.UtcNow;
            await _orderRepository.UpdateAsync(order);
            await _orderRepository.AddStatusHistoryAsync(new OrderStatusHistory
            {
                OrderId = order.Id,
                Status = "Paid",
                Comment = $"Payment completed successfully through {paymentMethod}."
            });
            await _emailNotificationRepository.AddAsync(new EmailNotification
            {
                OrderId = order.Id,
                Type = "OrderInvoice",
                Status = "Pending",
                AttemptCount = 0,
                CreatedAt = DateTime.UtcNow
            });

            await _unitOfWork.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        // Notification delivery is intentionally outside the transaction; its own
        // durable queue/claim mechanism handles retries without duplicating payment state.
        await ProcessPendingNotificationsAsync(cancellationToken);
    }

    public async Task ProcessPendingNotificationsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _emailNotificationService.ProcessPendingNotificationsAsync(10);
        cancellationToken.ThrowIfCancellationRequested();
    }
}
