using RashePharma.Domain.Entities;

namespace RashePharma.Application.Interfaces.Repositories;

public interface IPaymentWebhookEventRepository
{
    Task<bool> EnqueueIfNewAsync(PaymentWebhookEvent webhookEvent, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentWebhookEvent>> ClaimBatchAsync(int batchSize, CancellationToken cancellationToken = default);

    // Renews the current processing lease. Returns false if ownership has changed.
    Task<bool> RenewLeaseAsync(long id, Guid leaseToken, CancellationToken cancellationToken = default);

    // Returns false when the worker's lease has been replaced or the event is no longer processing.
    Task<bool> MarkProcessedAsync(long id, Guid leaseToken, CancellationToken cancellationToken = default);
    Task<bool> MarkFailedAsync(long id, Guid leaseToken, string error, DateTime nextAttemptAtUtc, bool terminal, CancellationToken cancellationToken = default);

    Task<PaymentWebhookEvent?> GetByIdAsync(long id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentWebhookEvent>> GetRecentAsync(int take, string? status = null, CancellationToken cancellationToken = default);
    Task<bool> RetryAsync(long id, string actor, CancellationToken cancellationToken = default);
}
