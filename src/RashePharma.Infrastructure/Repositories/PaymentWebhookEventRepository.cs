using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;

namespace RashePharma.Infrastructure.Repositories;

/// <summary>
/// SQL Server-backed webhook inbox. Claims are protected by row locks so multiple
/// API instances cannot process the same event concurrently. Lease tokens fence
/// workers whose leases have expired and subsequently been reclaimed.
/// </summary>
public sealed class PaymentWebhookEventRepository : IPaymentWebhookEventRepository
{
    private const int MaxAttempts = 8;
    private static readonly TimeSpan LeaseTimeout = TimeSpan.FromMinutes(5);
    private readonly ApplicationDbContext _db;

    public PaymentWebhookEventRepository(ApplicationDbContext db) => _db = db;

    public async Task<bool> EnqueueIfNewAsync(PaymentWebhookEvent item, CancellationToken ct = default)
    {
        // Fast path for normal sequential redelivery (for example, PayPal's Resend
        // action). This avoids a predictable unique-key exception and its error log.
        // The unique index below remains the concurrency arbiter for simultaneous
        // deliveries that both pass this check.
        var alreadyExists = await _db.PaymentWebhookEvents
            .AsNoTracking()
            .AnyAsync(
                existing => existing.Provider == item.Provider &&
                            existing.ProviderEventId == item.ProviderEventId,
                ct);

        if (alreadyExists)
            return false;

        _db.PaymentWebhookEvents.Add(item);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // SQL Server's unique index is the concurrency arbiter. A 2601/2627
            // can also come from a different unique constraint, so never classify
            // the exception as a duplicate without confirming this exact inbox key.
            _db.Entry(item).State = EntityState.Detached;

            var duplicateExists = await _db.PaymentWebhookEvents
                .AsNoTracking()
                .AnyAsync(
                    existing => existing.Provider == item.Provider &&
                                existing.ProviderEventId == item.ProviderEventId,
                    ct);

            if (duplicateExists)
                return false;

            // The violated unique constraint was unrelated to this webhook key.
            // Preserve the failure so the API returns 500 and PayPal retries.
            throw;
        }
    }

    public async Task<IReadOnlyList<PaymentWebhookEvent>> ClaimBatchAsync(int batchSize, CancellationToken ct = default)
    {
        if (batchSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(batchSize));

        var now = DateTime.UtcNow;
        var stale = now - LeaseTimeout;

        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        // A worker can crash after claiming its final allowed attempt. Reclaiming
        // that row would exceed the retry budget, while ignoring it would leave it
        // stuck in Processing forever. Terminalize expired final-attempt leases.
        await _db.PaymentWebhookEvents
            .Where(x => x.Status == "Processing" &&
                        x.ProcessingStartedAtUtc <= stale &&
                        x.AttemptCount >= MaxAttempts)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "DeadLetter")
                .SetProperty(x => x.ProcessingStartedAtUtc, (DateTime?)null)
                .SetProperty(x => x.LeaseToken, (Guid?)null)
                .SetProperty(x => x.LastError, "Worker lease expired after the maximum processing attempts."), ct);

        var items = await _db.PaymentWebhookEvents
            .FromSqlInterpolated($"""
                SELECT TOP ({batchSize}) *
                FROM PaymentWebhookEvents WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE
                    (Status IN ('Pending','Retry') AND NextAttemptAtUtc <= {now} AND AttemptCount < {MaxAttempts})
                    OR (Status = 'Processing' AND ProcessingStartedAtUtc <= {stale} AND AttemptCount < {MaxAttempts})
                ORDER BY ReceivedAtUtc
                """)
            .ToListAsync(ct);

        foreach (var item in items)
        {
            item.Status = "Processing";
            item.AttemptCount++;
            item.LastAttemptAtUtc = now;
            item.ProcessingStartedAtUtc = now;
            item.LeaseToken = Guid.NewGuid();
            item.LastError = null;
        }

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return items;
    }

    public async Task<bool> RenewLeaseAsync(long id, Guid leaseToken, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var affected = await _db.PaymentWebhookEvents
            .Where(x => x.Id == id &&
                        x.Status == "Processing" &&
                        x.LeaseToken == leaseToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ProcessingStartedAtUtc, now), ct);

        return affected == 1;
    }

    public async Task<bool> MarkProcessedAsync(long id, Guid leaseToken, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var affected = await _db.PaymentWebhookEvents
            .Where(x => x.Id == id &&
                        x.Status == "Processing" &&
                        x.LeaseToken == leaseToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "Processed")
                .SetProperty(x => x.ProcessedAtUtc, now)
                .SetProperty(x => x.ProcessingStartedAtUtc, (DateTime?)null)
                .SetProperty(x => x.LeaseToken, (Guid?)null)
                .SetProperty(x => x.LastError, (string?)null), ct);

        return affected == 1;
    }

    public async Task<bool> MarkFailedAsync(
        long id,
        Guid leaseToken,
        string error,
        DateTime nextAttemptAtUtc,
        bool terminal,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(error);

        var boundedError = error.Length <= 2000 ? error : error[..2000];
        var affected = await _db.PaymentWebhookEvents
            .Where(x => x.Id == id &&
                        x.Status == "Processing" &&
                        x.LeaseToken == leaseToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, terminal ? "DeadLetter" : "Retry")
                .SetProperty(x => x.NextAttemptAtUtc, nextAttemptAtUtc)
                .SetProperty(x => x.ProcessingStartedAtUtc, (DateTime?)null)
                .SetProperty(x => x.LeaseToken, (Guid?)null)
                .SetProperty(x => x.LastError, boundedError), ct);

        return affected == 1;
    }

    public Task<PaymentWebhookEvent?> GetByIdAsync(long id, CancellationToken ct = default) =>
        _db.PaymentWebhookEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<bool> RetryAsync(long id, string actor, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        var now = DateTime.UtcNow;
        var affected = await _db.PaymentWebhookEvents
            .Where(x => x.Id == id && x.Status != "Processed" && x.Status != "Processing")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "Retry")
                .SetProperty(x => x.AttemptCount, 0)
                .SetProperty(x => x.NextAttemptAtUtc, now)
                .SetProperty(x => x.ProcessingStartedAtUtc, (DateTime?)null)
                .SetProperty(x => x.LeaseToken, (Guid?)null)
                .SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.ManualRetryCount, x => x.ManualRetryCount + 1)
                .SetProperty(x => x.LastManualRetryBy, actor)
                .SetProperty(x => x.LastManualRetryAtUtc, now), ct);

        return affected == 1;
    }

    public async Task<IReadOnlyList<PaymentWebhookEvent>> GetRecentAsync(int take, string? status = null, CancellationToken ct = default)
    {
        if (take is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(take));

        var query = _db.PaymentWebhookEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(x => x.Status == status);

        return await query.OrderByDescending(x => x.ReceivedAtUtc).Take(take).ToListAsync(ct);
    }

    private static bool IsUniqueViolation(DbUpdateException ex)
    {
        // Provider exceptions may be wrapped by EF or another persistence layer.
        for (var current = ex.InnerException; current != null; current = current.InnerException)
        {
            if (current is SqlException { Number: 2601 or 2627 })
                return true;
        }

        return false;
    }
}
