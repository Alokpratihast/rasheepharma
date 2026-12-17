namespace RashePharma.Application.DTOs.Payments;

public sealed class CapturePayPalOrderRequest
{
    public string PayPalOrderId { get; set; } = string.Empty;
}
