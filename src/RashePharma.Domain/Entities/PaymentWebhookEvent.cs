namespace RashePharma.Domain.Entities;

/// <summary>
/// Durable inbox for payment-provider webhook deliveries.
/// ProviderEventId is the provider's immutable event identifier and is unique per provider.
/// </summary>
public sealed class PaymentWebhookEvent
{
    public long Id { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ProviderEventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? ProviderResourceId { get; set; }
    public string Payload { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";
    public int AttemptCount { get; set; }
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessingStartedAtUtc { get; set; }

    /// <summary>
    /// Fencing token for the current processing lease. A worker may update the event
    /// only while this token remains current in the database.
    /// </summary>
    public Guid? LeaseToken { get; set; }

    public DateTime? ProcessedAtUtc { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public string? LastError { get; set; }
    public string? CorrelationId { get; set; }
    public int ManualRetryCount { get; set; }
    public string? LastManualRetryBy { get; set; }
    public DateTime? LastManualRetryAtUtc { get; set; }
}
