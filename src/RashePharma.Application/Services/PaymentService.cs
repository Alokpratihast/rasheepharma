using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using RashePharma.Application.DTOs.Payments;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Stripe;
using Stripe.Checkout;
namespace RashePharma.Application.Services;
public class PaymentService : IPaymentService
{
    private readonly IOrderRepository _orderRepository;
    private readonly IPaymentRepository _paymentRepository;
    private readonly IPaymentWebhookEventRepository _paymentWebhookEventRepository;
    private readonly IPaymentCompletionService _paymentCompletionService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IConfiguration _configuration;
    public PaymentService(
        IOrderRepository orderRepository,
        IPaymentRepository paymentRepository,
        IPaymentWebhookEventRepository paymentWebhookEventRepository,
        IPaymentCompletionService paymentCompletionService,
        IUnitOfWork unitOfWork,
        IConfiguration configuration)
    {
        _orderRepository = orderRepository;
        _paymentRepository = paymentRepository;
        _unitOfWork = unitOfWork;
        _configuration = configuration;
        _paymentWebhookEventRepository = paymentWebhookEventRepository;
        _paymentCompletionService = paymentCompletionService;
    }
    public async Task<string> CreateCheckoutSessionAsync(
    int userId,
    CreateCheckoutSessionRequest request)
{
    // =========================================================
    // 1. Load the order
    // =========================================================
    var order = await _orderRepository
        .GetByIdAsync(request.OrderId);
    if (order == null)
    {
        throw new InvalidOperationException(
            "Order not found.");
    }
    // =========================================================
    // 2. Security check
    //    User can only pay for their own order
    // =========================================================
    if (order.UserId != userId)
    {
        throw new UnauthorizedAccessException(
            "You are not authorized to pay for this order.");
    }
    // =========================================================
    // 3. Only admin-approved B2B orders (or legacy direct orders)
    //    can enter checkout.
    // =========================================================
    var isApprovedB2bOrder = order.EnquiryId.HasValue &&
        (string.Equals(order.Status, "Approved", StringComparison.OrdinalIgnoreCase) ||
         (string.Equals(order.Status, "Pending", StringComparison.OrdinalIgnoreCase) &&
          order.ApprovedAtUtc.HasValue));
    var isPayableOrder = order.EnquiryId.HasValue
        ? isApprovedB2bOrder
        : string.Equals(order.Status, "Pending", StringComparison.OrdinalIgnoreCase);
    if (!isPayableOrder)
    {
        throw new InvalidOperationException(
            order.EnquiryId.HasValue
                ? "Only admin-approved B2B orders can be paid."
                : "Only pending orders can be paid.");
    }
    if (order.EnquiryId.HasValue && !order.ApprovedAtUtc.HasValue)
    {
        throw new InvalidOperationException(
            "This B2B order has no final admin approval timestamp.");
    }
    // =========================================================
    // 4. Only USD payments are supported
    // =========================================================
    if (!string.Equals(
            order.Currency,
            "USD",
            StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "Only USD payments are supported.");
    }
    // =========================================================
    // 5. Minimum order validation
    // =========================================================
    if (order.TotalAmount < 200m)
    {
        throw new InvalidOperationException(
            "Minimum order value is $200 USD.");
    }
    // =========================================================
    // 6. Order must contain items
    // =========================================================
    if (order.Items == null || !order.Items.Any())
    {
        throw new InvalidOperationException(
            "Order has no items.");
    }
    // =========================================================
    // 7. Build Stripe line items from the server-side order
    // =========================================================
    var lineItems = order.Items.Select(item =>
        new SessionLineItemOptions
        {
            PriceData =
                new SessionLineItemPriceDataOptions
                {
                    Currency = "usd",
                    ProductData =
                        new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = item.ProductName,
                            Description =
                                $"{item.Strength} - {item.PackSize}"
                        },
                    UnitAmount =
                        checked(
                            (long)(item.UnitPrice * 100m))
                },
            Quantity = item.Quantity
        }).ToList();
    // =========================================================
    // 8. Calculate the amount that will actually be sent to
    //    Stripe.
    //
    //    This prevents client/order total manipulation.
    // =========================================================
    var calculatedStripeAmount =
        lineItems.Sum(item =>
            item.PriceData!.UnitAmount!.Value *
            item.Quantity!.Value);
    var expectedStripeAmount =
        checked((long)(order.TotalAmount * 100m));
    if (calculatedStripeAmount != expectedStripeAmount)
    {
        throw new InvalidOperationException(
            "Order total does not match the checkout amount.");
    }
    // =========================================================
    // 9. Frontend URL configuration
    // =========================================================
    var frontendBaseUrl =
        _configuration["Frontend:BaseUrl"];
    if (string.IsNullOrWhiteSpace(frontendBaseUrl))
    {
        throw new InvalidOperationException(
            "Frontend base URL is not configured.");
    }
    frontendBaseUrl =
        frontendBaseUrl.TrimEnd('/');
    // =========================================================
    // 10. Find an existing active checkout/payment attempt.
    // =========================================================
    var existingPayment =
        await _paymentRepository
            .GetActiveCheckoutByOrderIdAsync(order.Id);

    if (existingPayment != null &&
        !string.Equals(existingPayment.PaymentMethod, "Stripe", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "Another payment provider already has an active checkout for this order.");
    }

    Payment? payment = null;

    if (existingPayment != null)
    {
        // =====================================================
        // Existing payment found. Reuse it when possible.
        // =====================================================
        payment = existingPayment;

        if (!string.IsNullOrWhiteSpace(payment.StripeSessionId))
        {
            var existingSessionService = new SessionService();

            var existingSession =
                await existingSessionService.GetAsync(
                    payment.StripeSessionId);

            // Reuse only an active/open Checkout Session.
            if (existingSession.Status == "open" &&
                !string.IsNullOrWhiteSpace(existingSession.Url))
            {
                return existingSession.Url;
            }

            // The old Checkout Session expired. Cancel the old
            // payment attempt so a completely new attempt can be created.
            if (existingSession.Status == "expired")
            {
                var cancelled = await _paymentRepository.TryUpdateStripeStatusAsync(
                    payment.Id,
                    payment.StripeSessionId,
                    "Cancelled",
                    "Stripe Checkout Session expired.");

                if (!cancelled)
                    throw new InvalidOperationException(
                        "Stripe payment state changed while the expired checkout was being reconciled. Refresh the order before retrying.");

                // This forces creation of a NEW Payment below with a NEW idempotency key.
                payment = null;
            }
        }

        // Existing active payment has no usable Stripe Session.
        // Retry using its SAME persisted idempotency key.
        if (payment != null &&
            string.IsNullOrWhiteSpace(payment.CheckoutIdempotencyKey))
        {
            payment.CheckoutIdempotencyKey =
                Guid.NewGuid().ToString("N");
            payment.UpdatedAt = DateTime.UtcNow;

            await _paymentRepository.UpdateAsync(payment);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    // =========================================================
    // No usable active payment exists. Create a NEW payment attempt.
    // A new attempt always receives a NEW Stripe idempotency key.
    // =========================================================
    if (payment == null)
    {
        payment = new Payment
        {
            OrderId = order.Id,
            Amount = order.TotalAmount,
            Currency = "USD",
            Status = "Pending",
            PaymentMethod = "Stripe",
            CheckoutIdempotencyKey =
                Guid.NewGuid().ToString("N"),
            CreatedAt = DateTime.UtcNow
        };

        try
        {
            await _paymentRepository.AddAsync(payment);
            await _unitOfWork.SaveChangesAsync();
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            // Another request created the active payment at the same time.
            var existingPaymentAfterRace =
                await _paymentRepository
                    .GetActiveCheckoutByOrderIdAsync(order.Id);

            if (existingPaymentAfterRace == null)
            {
                throw;
            }

            if (!string.Equals(existingPaymentAfterRace.PaymentMethod, "Stripe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Another payment provider already has an active checkout for this order.");

            payment = existingPaymentAfterRace;
        }
    }

    try
    {
        // =====================================================
        // 11. Create Stripe Checkout options
        // =====================================================
        var options = new SessionCreateOptions
        {
            Mode = "payment",
            LineItems = lineItems,
            SuccessUrl =
                $"{frontendBaseUrl}/payment/success" +
                "?session_id={CHECKOUT_SESSION_ID}",
            CancelUrl =
                $"{frontendBaseUrl}/payment/cancel",
            Metadata =
                new Dictionary<string, string>
                {
                    ["OrderId"] =
                        order.Id.ToString(),
                    ["OrderNumber"] =
                        order.OrderNumber,
                    ["PaymentId"] =
                        payment.Id.ToString()
                }
        };
        // =====================================================
        // 12. Stripe idempotency
        //
        //     If our server crashes after Stripe creates
        //     the session but before we save StripeSessionId,
        //     retrying with this SAME key tells Stripe:
        //
        //     "This is the same operation."
        //
        //     Stripe can then return the original result
        //     instead of creating another Checkout Session.
        // =====================================================
        var stripeRequestOptions =
            new RequestOptions
            {
                IdempotencyKey =
                    payment.CheckoutIdempotencyKey
            };
        var service =
            new SessionService();
        var session =
            await service.CreateAsync(
                options,
                stripeRequestOptions);
        // =====================================================
        // 13. Save Stripe's Checkout Session ID
        // =====================================================
        payment.StripeSessionId =
            session.Id;
        payment.Status = "Pending";
        payment.UpdatedAt =
            DateTime.UtcNow;
        payment.FailureReason = null;
        await _paymentRepository
            .UpdateAsync(payment);
        await _unitOfWork.SaveChangesAsync();
        // =====================================================
        // 14. Return Checkout URL to frontend
        // =====================================================
        return session.Url;
    }
    catch
    {
        // =====================================================
        // 15. Stripe/API failure
        //
        // Keep the payment record so the same
        // CheckoutIdempotencyKey can be reused on retry.
        // =====================================================
        payment.Status = "Failed";
        payment.FailureReason =
            "Unable to create Stripe Checkout Session.";
        payment.UpdatedAt =
            DateTime.UtcNow;
        await _paymentRepository
            .UpdateAsync(payment);
        await _unitOfWork.SaveChangesAsync();
        throw;
    }
}

    public async Task HandleWebhookAsync(string json, string stripeSignature)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Stripe webhook payload is empty.");

        var webhookSecret = _configuration["Stripe:WebhookSecret"]
            ?? Environment.GetEnvironmentVariable("Stripe__WebhookSecret");
        if (string.IsNullOrWhiteSpace(webhookSecret))
            throw new InvalidOperationException("Stripe webhook secret is not configured.");

        Stripe.Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(
                json, stripeSignature, webhookSecret, throwOnApiVersionMismatch: false);
        }
        catch (StripeException ex)
        {
            throw new InvalidOperationException("Invalid Stripe webhook signature.", ex);
        }

        if (string.IsNullOrWhiteSpace(stripeEvent.Id) || string.IsNullOrWhiteSpace(stripeEvent.Type))
            throw new InvalidOperationException("Stripe webhook event ID or type is missing.");

        var session = stripeEvent.Data?.Object as Session;
        await _paymentWebhookEventRepository.EnqueueIfNewAsync(new PaymentWebhookEvent
        {
            Provider = "Stripe",
            ProviderEventId = stripeEvent.Id,
            EventType = stripeEvent.Type,
            ProviderResourceId = session?.Id,
            Payload = json,
            Status = "Pending",
            ReceivedAtUtc = DateTime.UtcNow,
            NextAttemptAtUtc = DateTime.UtcNow
        });
    }

    public async Task ProcessVerifiedWebhookAsync(string json, CancellationToken cancellationToken = default)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var eventType = ReadString(root, "type");
        if (string.IsNullOrWhiteSpace(eventType))
            throw new InvalidOperationException("Stripe webhook event type is missing.");

        if (eventType is "checkout.session.expired" or "checkout.session.async_payment_failed")
        {
            var failedSession = GetSession(root);
            var paymentId = ReadPaymentId(failedSession);
            var sessionId = ReadString(failedSession, "id")
                ?? throw new InvalidOperationException("Stripe Checkout Session ID is missing.");
            await _paymentRepository.TryUpdateStripeStatusAsync(
                paymentId,
                sessionId,
                eventType == "checkout.session.expired" ? "Cancelled" : "Failed",
                eventType == "checkout.session.expired"
                    ? "Stripe Checkout Session expired."
                    : "Stripe asynchronous payment failed.",
                cancellationToken);
            return;
        }

        if (eventType is not ("checkout.session.completed" or "checkout.session.async_payment_succeeded"))
            return;

        var session = GetSession(root);
        var completedSessionId = ReadString(session, "id")
            ?? throw new InvalidOperationException("Stripe Checkout Session ID is missing.");
        var paymentIdValue = ReadPaymentId(session);
        var orderId = ReadMetadataInt(session, "OrderId");
        var orderNumber = ReadMetadata(session, "OrderNumber");

        var stripePaymentStatus = ReadString(session, "payment_status");
        if (!string.Equals(stripePaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            // Delayed payment methods first emit checkout.session.completed with
            // payment_status=unpaid and later emit async_payment_succeeded.
            if (eventType == "checkout.session.completed" &&
                string.Equals(stripePaymentStatus, "unpaid", StringComparison.OrdinalIgnoreCase))
                return;

            throw new InvalidOperationException("Stripe payment has not been completed.");
        }
        if (!string.Equals(ReadString(session, "currency"), "usd", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Stripe payment currency must be USD.");

        var amountTotal = session.TryGetProperty("amount_total", out var amountElement) &&
                          amountElement.TryGetInt64(out var parsedAmount)
            ? parsedAmount
            : throw new InvalidOperationException("Stripe payment amount is missing.");

        var paymentIntentId = ReadObjectId(session, "payment_intent")
            ?? throw new InvalidOperationException("Stripe PaymentIntent ID is missing.");
        var customerId = ReadObjectId(session, "customer");

        var payment = await _paymentRepository.GetByIdAsync(paymentIdValue)
            ?? throw new InvalidOperationException("Payment record not found.");
        if (!string.Equals(payment.PaymentMethod, "Stripe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Payment attempt does not belong to Stripe.");
        if (payment.OrderId != orderId)
            throw new InvalidOperationException("Payment does not belong to the specified order.");
        if (!string.Equals(payment.StripeSessionId, completedSessionId, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe Session does not match the payment record.");
        if (payment.StripePaymentIntentId != null &&
            !string.Equals(payment.StripePaymentIntentId, paymentIntentId, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe PaymentIntent does not match the payment record.");

        var order = await _orderRepository.GetByIdAsync(payment.OrderId)
            ?? throw new InvalidOperationException("Order associated with payment was not found.");
        if (order.Id != orderId || !string.Equals(order.OrderNumber, orderNumber, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe order reference does not match the order.");
        if (!string.Equals(order.Currency, "USD", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(payment.Currency, "USD", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Payment and order currency must be USD.");
        if (order.TotalAmount < 200m)
            throw new InvalidOperationException("Order does not meet the minimum payment amount.");
        if (payment.Amount != order.TotalAmount)
            throw new InvalidOperationException("Stored payment amount does not match the approved order total.");

        var expectedAmount = checked((long)(order.TotalAmount * 100m));
        if (amountTotal != expectedAmount)
            throw new InvalidOperationException("Stripe payment amount does not match the order total.");

        var isApprovedB2bOrder = order.EnquiryId.HasValue &&
            (string.Equals(order.Status, "Approved", StringComparison.OrdinalIgnoreCase) ||
             (string.Equals(order.Status, "Pending", StringComparison.OrdinalIgnoreCase) && order.ApprovedAtUtc.HasValue));
        var isUnpaidOrder = order.EnquiryId.HasValue
            ? isApprovedB2bOrder
            : string.Equals(order.Status, "Pending", StringComparison.OrdinalIgnoreCase);
        if (!isUnpaidOrder || (order.EnquiryId.HasValue && !order.ApprovedAtUtc.HasValue))
            throw new InvalidOperationException("Only an unpaid, approved order can be completed by Stripe.");

        await _paymentCompletionService.CompleteAsync(
            payment, order, "Stripe", paymentIntentId, customerId, cancellationToken);
    }

    private static JsonElement GetSession(JsonElement root)
    {
        if (root.TryGetProperty("data", out var data) &&
            data.TryGetProperty("object", out var session) &&
            session.ValueKind == JsonValueKind.Object)
            return session;

        throw new InvalidOperationException("Stripe Checkout Session is missing.");
    }

    private static int ReadPaymentId(JsonElement session) => ReadMetadataInt(session, "PaymentId");

    private static int ReadMetadataInt(JsonElement session, string key)
    {
        var value = ReadMetadata(session, key);
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : throw new InvalidOperationException($"Stripe {key} metadata is invalid.");
    }

    private static string ReadMetadata(JsonElement session, string key)
    {
        if (session.TryGetProperty("metadata", out var metadata) &&
            metadata.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(value.GetString()))
            return value.GetString()!;

        throw new InvalidOperationException($"Stripe {key} metadata is missing.");
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? ReadObjectId(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        return value.ValueKind == JsonValueKind.Object ? ReadString(value, "id") : null;
    }
}
