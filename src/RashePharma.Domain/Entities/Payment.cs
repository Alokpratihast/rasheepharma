namespace RashePharma.Domain.Entities;

public class Payment
{
    public int Id { get; set; }

    // Order
    public int OrderId { get; set; }

    // Payment Details
    public decimal Amount { get; set; }

    public string Currency { get; set; } = "USD";

    public string Status { get; set; } = "Pending";

    public string? PaymentMethod { get; set; }

    // Stripe details are retained for historical payment records/webhooks.
    public string? StripeSessionId { get; set; }

    public string? StripePaymentIntentId { get; set; }

    public string? StripeCustomerId { get; set; }

    // PayPal Orders v2 identifiers for the active checkout provider.
    public string? PayPalOrderId { get; set; }

    public string? PayPalCaptureId { get; set; }

    // Failure Information
    public string? FailureReason { get; set; }

    // Checkout Idempotency
    public string? CheckoutIdempotencyKey { get; set; }
    // Timestamps
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }

    // Navigation Property
    public Order Order { get; set; } = null!;
}
