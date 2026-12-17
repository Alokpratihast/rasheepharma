namespace RashePharma.Application.Interfaces.Services;

public interface IPayPalPaymentService
{
    Task<PayPalCheckoutResult> CreateOrderAsync(int userId, int orderId);
    Task<PayPalCaptureResult> CaptureOrderAsync(int userId, string payPalOrderId);
    Task HandleWebhookAsync(string json, IReadOnlyDictionary<string, string> headers);
}

public sealed record PayPalCheckoutResult(
    string? CheckoutUrl,
    bool IsPaid,
    string OrderNumber);

public sealed record PayPalCaptureResult(
    string OrderNumber,
    string Status);
