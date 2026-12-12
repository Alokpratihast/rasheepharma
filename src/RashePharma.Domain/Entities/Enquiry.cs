namespace RashePharma.Domain.Entities;

public class Enquiry
{
    public int Id { get; set; }

    public int? UserId { get; set; }

    public string EnquiryNumber { get; set; } = string.Empty;

    public string CustomerName { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string? PhoneNumber { get; set; }

    public string Country { get; set; } = string.Empty;

    public string? BusinessType { get; set; }

    public string? Message { get; set; }

    public string Status { get; set; } = "Pending";

    // Delivery address captured at enquiry submission (immutable snapshot).
    public string? ShippingAddressLine1 { get; set; }
    public string? ShippingAddressLine2 { get; set; }
    public string? ShippingCity { get; set; }
    public string? ShippingState { get; set; }
    public string? ShippingPostalCode { get; set; }
    public string? ShippingCountry { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }

    // Navigation Properties
    public User? User { get; set; }

    public ICollection<EnquiryItem> Items { get; set; }
        = new List<EnquiryItem>();

    public ICollection<EmailNotification> EmailNotifications { get; set; }
        = new List<EmailNotification>();
}