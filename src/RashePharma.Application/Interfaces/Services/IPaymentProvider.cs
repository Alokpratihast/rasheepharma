namespace RashePharma.Application.Interfaces.Services;

/// <summary>
/// Provider-neutral checkout and capture contract. Gateway SDKs and payloads
/// must remain inside their provider adapter implementations.
/// </summary>
public interface IPaymentProvider
{
    string ProviderName { get; }

    Task<PaymentCheckoutResult> CreateCheckoutAsync(
        PaymentCheckoutRequest request,
        CancellationToken cancellationToken = default);

    Task<PaymentCaptureResult> CaptureAsync(
        PaymentCaptureRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record PaymentCheckoutRequest(int UserId, int OrderId);

public sealed record PaymentCheckoutResult(
    string? CheckoutUrl,
    bool IsPaid,
    string OrderNumber);

public sealed record PaymentCaptureRequest(int UserId, string ProviderOrderId);

public sealed record PaymentCaptureResult(
    string OrderNumber,
    string Status);

/// <summary>Resolves a registered provider by its stable provider key.</summary>
public interface IPaymentProviderResolver
{
    IPaymentProvider GetRequired(string providerName);
}
