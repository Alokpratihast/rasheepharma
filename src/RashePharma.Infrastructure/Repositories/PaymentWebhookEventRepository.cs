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
        _db.PaymentWebhookEvents.Add(item);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            _db.Entry(item).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<IReadOnlyList<PaymentWebhookEvent>> ClaimBatchAsync(int batchSize, CancellationToken ct = default)
    {
        if (batchSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(batchSize));

        var now = DateTime.UtcNow;
        var stale = now - LeaseTimeout;

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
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
        var item = await _db.PaymentWebhookEvents.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (item is null || item.Status is "Processed" or "Processing") return false;

        item.Status = "Retry";
        item.AttemptCount = 0;
        item.NextAttemptAtUtc = DateTime.UtcNow;
        item.ProcessingStartedAtUtc = null;
        item.LeaseToken = null;
        item.LastError = null;
        item.ManualRetryCount++;
        item.LastManualRetryBy = actor;
        item.LastManualRetryAtUtc = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<PaymentWebhookEvent>> GetRecentAsync(int take, string? status = null, CancellationToken ct = default)
    {
        if (take is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(take));

        var query = _db.PaymentWebhookEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(x => x.Status == status);

        return await query.OrderByDescending(x => x.ReceivedAtUtc).Take(take).ToListAsync(ct);
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2601 or 2627 };
}
