using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Infrastructure.Services;

/// <summary>
/// PayPal adapter for the provider-neutral checkout/capture contract.
/// PayPal-specific API details remain in IPayPalPaymentService.
/// </summary>
public sealed class PayPalPaymentProvider : IPaymentProvider
{
    private readonly IPayPalPaymentService _payPalPaymentService;

    public PayPalPaymentProvider(IPayPalPaymentService payPalPaymentService)
    {
        _payPalPaymentService = payPalPaymentService
            ?? throw new ArgumentNullException(nameof(payPalPaymentService));
    }

    public string ProviderName => "PayPal";

    public async Task<PaymentCheckoutResult> CreateCheckoutAsync(
        PaymentCheckoutRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var result = await _payPalPaymentService.CreateOrderAsync(
            request.UserId,
            request.OrderId);

        return new PaymentCheckoutResult(
            result.CheckoutUrl,
            result.IsPaid,
            result.OrderNumber);
    }

    public async Task<PaymentCaptureResult> CaptureAsync(
        PaymentCaptureRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProviderOrderId);
        cancellationToken.ThrowIfCancellationRequested();

        var result = await _payPalPaymentService.CaptureOrderAsync(
            request.UserId,
            request.ProviderOrderId);

        return new PaymentCaptureResult(
            result.OrderNumber,
            result.Status);
    }
}
