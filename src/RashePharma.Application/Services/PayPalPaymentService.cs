using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Application.Services;

public sealed class PayPalPaymentService : IPayPalPaymentService
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly IOrderRepository _orderRepository;
    private readonly IPaymentRepository _paymentRepository;
    private readonly IPaymentWebhookEventRepository _paymentWebhookEventRepository;
    private readonly IPaymentCompletionService _paymentCompletionService;
    private readonly IUnitOfWork _unitOfWork;

    public PayPalPaymentService(
        HttpClient httpClient,
        IConfiguration configuration,
        IOrderRepository orderRepository,
        IPaymentRepository paymentRepository,
        IPaymentWebhookEventRepository paymentWebhookEventRepository,
        IPaymentCompletionService paymentCompletionService,
        IUnitOfWork unitOfWork)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _orderRepository = orderRepository;
        _paymentRepository = paymentRepository;
        _paymentWebhookEventRepository = paymentWebhookEventRepository;
        _paymentCompletionService = paymentCompletionService;
        _unitOfWork = unitOfWork;
    }

    public async Task<PayPalCheckoutResult> CreateOrderAsync(int userId, int orderId)
    {
        var order = await _orderRepository.GetByIdAsync(orderId)
            ?? throw new InvalidOperationException("Order not found.");
        EnsureUserOwnsOrder(order, userId);
        EnsureOrderPayable(order);

        var payment = await _paymentRepository.GetActiveCheckoutByOrderIdAsync(order.Id);
        if (payment != null &&
            !string.Equals(payment.PaymentMethod, "PayPal", StringComparison.OrdinalIgnoreCase))
        {
            // Do not call a retired provider. Preserve the historical payment row and
            // close only its local active-checkout state before starting PayPal.
            payment.Status = "Cancelled";
            payment.FailureReason = "Replaced by PayPal checkout.";
            payment.UpdatedAt = DateTime.UtcNow;
            await _paymentRepository.UpdateAsync(payment);
            await _unitOfWork.SaveChangesAsync();
            payment = null;
        }

        if (payment?.Status == "Completed")
            return new PayPalCheckoutResult(null, true, order.OrderNumber);

        if (payment != null &&
            (payment.Amount != order.TotalAmount ||
             !string.Equals(payment.Currency, order.Currency, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Stored payment does not match this order total.");

        if (payment == null)
        {
            payment = new Payment
            {
                OrderId = order.Id,
                Amount = order.TotalAmount,
                Currency = "USD",
                Status = "Pending",
                PaymentMethod = "PayPal",
                CheckoutIdempotencyKey = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTime.UtcNow
            };
            await _paymentRepository.AddAsync(payment);
            try
            {
                await _unitOfWork.SaveChangesAsync();
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateException)
            {
                var concurrentPayment = await _paymentRepository.GetActiveCheckoutByOrderIdAsync(order.Id);
                if (concurrentPayment == null)
                    throw;

                payment = concurrentPayment;
                if (!string.Equals(payment.PaymentMethod, "PayPal", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Another payment attempt is already active for this order.");
            }
        }
        else if (payment.Status == "Failed")
        {
            payment.Status = "Pending";
            payment.FailureReason = null;
            payment.UpdatedAt = DateTime.UtcNow;
            await _paymentRepository.UpdateAsync(payment);
            await _unitOfWork.SaveChangesAsync();
        }

        if (!string.IsNullOrWhiteSpace(payment.PayPalOrderId))
        {
            JsonDocument? priorPayPalOrder = null;
            try
            {
                priorPayPalOrder = await GetPayPalOrderAsync(payment.PayPalOrderId);
            }
            catch (PayPalApiException ex) when (
                ex.StatusCode == HttpStatusCode.NotFound &&
                string.Equals(ex.ProviderErrorName, "RESOURCE_NOT_FOUND", StringComparison.OrdinalIgnoreCase))
            {
                // The provider no longer knows this checkout. Clear only this confirmed
                // stale resource so a new idempotent PayPal order can be created below.
                payment.PayPalOrderId = null;
                payment.CheckoutIdempotencyKey = Guid.NewGuid().ToString("N");
                payment.UpdatedAt = DateTime.UtcNow;
                await _paymentRepository.UpdateAsync(payment);
                await _unitOfWork.SaveChangesAsync();
            }

            if (priorPayPalOrder != null)
            {
            using (priorPayPalOrder)
            {
            var priorStatus = ReadString(priorPayPalOrder.RootElement, "status");

            if (string.Equals(priorStatus, "COMPLETED", StringComparison.OrdinalIgnoreCase))
            {
                await PersistCompletedPaymentAsync(payment, order, priorPayPalOrder.RootElement);
                return new PayPalCheckoutResult(null, true, order.OrderNumber);
            }

            if (string.Equals(priorStatus, "APPROVED", StringComparison.OrdinalIgnoreCase))
            {
                var priorPayPalOrderId = payment.PayPalOrderId;
                using var captured = await CaptureAtPayPalAsync(payment);
                using var latest = await GetPayPalOrderAsync(priorPayPalOrderId!);
                await PersistCompletedPaymentAsync(payment, order, latest.RootElement);
                return new PayPalCheckoutResult(null, true, order.OrderNumber);
            }

            if (string.Equals(priorStatus, "CREATED", StringComparison.OrdinalIgnoreCase))
            {
                var priorApprovalUrl = FindApprovalUrl(priorPayPalOrder.RootElement);
                if (priorApprovalUrl != null)
                    return new PayPalCheckoutResult(priorApprovalUrl, false, order.OrderNumber);
            }

            payment.PayPalOrderId = null;
            payment.CheckoutIdempotencyKey = Guid.NewGuid().ToString("N");
            payment.UpdatedAt = DateTime.UtcNow;
            await _paymentRepository.UpdateAsync(payment);
            await _unitOfWork.SaveChangesAsync();
            }
            }
        }

        var frontendBaseUrl = _configuration["Frontend:BaseUrl"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(frontendBaseUrl))
            throw new InvalidOperationException("Frontend base URL is not configured.");

        try
        {
            var createRequest = new
            {
                intent = "CAPTURE",
                purchase_units = new[]
                {
                    new
                    {
                        reference_id = order.OrderNumber,
                        custom_id = payment.Id.ToString(CultureInfo.InvariantCulture),
                        invoice_id = order.OrderNumber,
                        amount = new
                        {
                            currency_code = "USD",
                            value = FormatAmount(order.TotalAmount)
                        }
                    }
                },
                application_context = new
                {
                    brand_name = "Rashe Lifesciences",
                    user_action = "PAY_NOW",
                    return_url = $"{frontendBaseUrl}/payment/success",
                    cancel_url = $"{frontendBaseUrl}/payment/cancel"
                }
            };

            using var created = await SendPayPalAsync(
                HttpMethod.Post,
                "/v2/checkout/orders",
                createRequest,
                payment.CheckoutIdempotencyKey);
            using var createdDocument = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
            var root = createdDocument.RootElement;
            var payPalOrderId = ReadString(root, "id");
            var approvalUrl = FindApprovalUrl(root);

            if (string.IsNullOrWhiteSpace(payPalOrderId) || string.IsNullOrWhiteSpace(approvalUrl))
                throw new InvalidOperationException("PayPal did not return a valid approval URL.");

            payment.PayPalOrderId = payPalOrderId;
            payment.Status = "Pending";
            payment.FailureReason = null;
            payment.UpdatedAt = DateTime.UtcNow;
            await _paymentRepository.UpdateAsync(payment);
            await _unitOfWork.SaveChangesAsync();

            return new PayPalCheckoutResult(approvalUrl, false, order.OrderNumber);
        }
        catch
        {
            payment.Status = "Failed";
            payment.FailureReason = "Unable to create PayPal checkout order.";
            payment.UpdatedAt = DateTime.UtcNow;
            await _paymentRepository.UpdateAsync(payment);
            await _unitOfWork.SaveChangesAsync();
            throw;
        }
    }

    public async Task<PayPalCaptureResult> CaptureOrderAsync(int userId, string payPalOrderId)
    {
        if (string.IsNullOrWhiteSpace(payPalOrderId))
            throw new InvalidOperationException("PayPal order ID is required.");

        var payment = await _paymentRepository.GetByPayPalOrderIdAsync(payPalOrderId)
            ?? throw new InvalidOperationException("PayPal payment was not found.");
        var order = payment.Order
            ?? throw new InvalidOperationException("Order associated with this payment was not found.");

        EnsureUserOwnsOrder(order, userId);
        if (payment.Status == "Completed")
            return new PayPalCaptureResult(order.OrderNumber, order.Status);
        EnsureOrderPayable(order);

        using var providerOrder = await GetPayPalOrderAsync(payPalOrderId);
        var status = ReadString(providerOrder.RootElement, "status");
        if (string.Equals(status, "APPROVED", StringComparison.OrdinalIgnoreCase))
        {
            using var captured = await CaptureAtPayPalAsync(payment);
            using var latest = await GetPayPalOrderAsync(payPalOrderId);
            await PersistCompletedPaymentAsync(payment, order, latest.RootElement);
        }
        else if (string.Equals(status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
        {
            await PersistCompletedPaymentAsync(payment, order, providerOrder.RootElement);
        }
        else
        {
            throw new InvalidOperationException("PayPal payment has not been approved.");
        }

        return new PayPalCaptureResult(order.OrderNumber, "Paid");
    }

    public async Task HandleWebhookAsync(string json, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("PayPal webhook payload is empty.");

        using var eventDocument = JsonDocument.Parse(json);
        var webhookId = _configuration["PayPal:WebhookId"]
            ?? Environment.GetEnvironmentVariable("PayPal__WebhookId");
        if (string.IsNullOrWhiteSpace(webhookId))
            throw new InvalidOperationException("PayPal webhook ID is not configured.");

        string Header(string name) =>
            headers.TryGetValue(name, out var value) ? value : string.Empty;

        var verificationRequest = new
        {
            auth_algo = Header("PAYPAL-AUTH-ALGO"),
            cert_url = Header("PAYPAL-CERT-URL"),
            transmission_id = Header("PAYPAL-TRANSMISSION-ID"),
            transmission_sig = Header("PAYPAL-TRANSMISSION-SIG"),
            transmission_time = Header("PAYPAL-TRANSMISSION-TIME"),
            webhook_id = webhookId,
            webhook_event = eventDocument.RootElement.Clone()
        };

        if (new[] { verificationRequest.auth_algo, verificationRequest.cert_url,
                    verificationRequest.transmission_id, verificationRequest.transmission_sig,
                    verificationRequest.transmission_time }.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("Required PayPal webhook signature headers are missing.");

        using var verificationResponse = await SendPayPalAsync(
            HttpMethod.Post,
            "/v1/notifications/verify-webhook-signature",
            verificationRequest,
            cancellationToken: cancellationToken);
        using var verificationDocument = await JsonDocument.ParseAsync(
            await verificationResponse.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);

        if (!string.Equals(
                ReadString(verificationDocument.RootElement, "verification_status"),
                "SUCCESS",
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("PayPal webhook signature verification failed.");

        var root = eventDocument.RootElement;
        var eventId = ReadString(root, "id");
        var eventType = ReadString(root, "event_type");
        if (string.IsNullOrWhiteSpace(eventId) || string.IsNullOrWhiteSpace(eventType))
            throw new InvalidOperationException("PayPal webhook event ID or type is missing.");

        string? resourceId = null;
        if (root.TryGetProperty("resource", out var resource))
        {
            resourceId = ReadString(resource, "id");
            if (resource.TryGetProperty("supplementary_data", out var supplementaryData) &&
                supplementaryData.TryGetProperty("related_ids", out var relatedIds))
                resourceId = ReadString(relatedIds, "order_id") ?? resourceId;
        }

        await _paymentWebhookEventRepository.EnqueueIfNewAsync(new PaymentWebhookEvent
        {
            Provider = "PayPal",
            ProviderEventId = eventId,
            EventType = eventType,
            ProviderResourceId = resourceId,
            Payload = json,
            Status = "Pending",
            ReceivedAtUtc = DateTime.UtcNow,
            NextAttemptAtUtc = DateTime.UtcNow
        }, cancellationToken);
    }

    public async Task ProcessVerifiedWebhookAsync(string json, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var eventDocument = JsonDocument.Parse(json);
        var root = eventDocument.RootElement;
        var eventType = ReadString(root, "event_type");
        if (!string.Equals(eventType, "PAYMENT.CAPTURE.COMPLETED", StringComparison.OrdinalIgnoreCase))
            return;

        if (!root.TryGetProperty("resource", out var resource) ||
            !resource.TryGetProperty("supplementary_data", out var supplementaryData) ||
            !supplementaryData.TryGetProperty("related_ids", out var relatedIds))
            throw new InvalidOperationException("PayPal capture webhook is missing its related order ID.");

        var payPalOrderId = ReadString(relatedIds, "order_id");
        if (string.IsNullOrWhiteSpace(payPalOrderId))
            throw new InvalidOperationException("PayPal capture webhook is missing its related order ID.");

        var payment = await _paymentRepository.GetByPayPalOrderIdAsync(payPalOrderId);
        if (payment == null)
            return;

        if (string.Equals(payment.Status, "Completed", StringComparison.OrdinalIgnoreCase))
        {
            // Payment state is already committed. Retry any durable pending invoice notification
            // without re-running payment completion or creating duplicate order side effects.
            await _paymentCompletionService.ProcessPendingNotificationsAsync(cancellationToken);
            return;
        }

        var order = payment.Order
            ?? throw new InvalidOperationException("Order associated with this PayPal payment was not found.");

        EnsureOrderPayable(order);
        using var providerOrder = await GetPayPalOrderAsync(payPalOrderId, cancellationToken);
        await PersistCompletedPaymentAsync(payment, order, providerOrder.RootElement, cancellationToken);
    }

    private async Task<JsonDocument> GetPayPalOrderAsync(string payPalOrderId, CancellationToken cancellationToken = default)
    {
        using var response = await SendPayPalAsync(
            HttpMethod.Get,
            $"/v2/checkout/orders/{Uri.EscapeDataString(payPalOrderId)}",
            cancellationToken: cancellationToken);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
    }

    private async Task<JsonDocument> CaptureAtPayPalAsync(Payment payment)
    {
        var orderId = payment.PayPalOrderId
            ?? throw new InvalidOperationException("PayPal order ID is missing from the payment record.");
        var keyInput = Encoding.UTF8.GetBytes($"capture:{payment.Id}:{payment.CheckoutIdempotencyKey}");
        var requestId = Convert.ToHexString(SHA256.HashData(keyInput).AsSpan(0, 16));

        try
        {
            using var response = await SendPayPalAsync(
                HttpMethod.Post,
                $"/v2/checkout/orders/{Uri.EscapeDataString(orderId)}/capture",
                new { },
                requestId);
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        }
        catch (InvalidOperationException)
        {
            // If PayPal captured the payment but our request timed out, reconcile
            // against PayPal's order before treating the attempt as failed.
            using var latest = await GetPayPalOrderAsync(orderId);
            if (string.Equals(ReadString(latest.RootElement, "status"), "COMPLETED", StringComparison.OrdinalIgnoreCase))
                return JsonDocument.Parse(latest.RootElement.GetRawText());
            throw;
        }
    }

    private async Task PersistCompletedPaymentAsync(Payment payment, Order order, JsonElement providerOrder, CancellationToken cancellationToken = default)
    {
        if (string.Equals(payment.Status, "Completed", StringComparison.OrdinalIgnoreCase))
            return;

        if (!string.Equals(ReadString(providerOrder, "status"), "COMPLETED", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("PayPal has not completed this payment.");

        if (!providerOrder.TryGetProperty("purchase_units", out var units) || units.GetArrayLength() != 1)
            throw new InvalidOperationException("PayPal returned an invalid purchase unit.");

        var unit = units[0];
        if (!string.Equals(ReadString(unit, "custom_id"), payment.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) ||
            !string.Equals(ReadString(unit, "invoice_id"), order.OrderNumber, StringComparison.Ordinal) ||
            !string.Equals(ReadString(unit, "reference_id"), order.OrderNumber, StringComparison.Ordinal))
            throw new InvalidOperationException("PayPal payment does not match this order.");

        if (!unit.TryGetProperty("payments", out var payments) ||
            !payments.TryGetProperty("captures", out var captures) ||
            captures.GetArrayLength() == 0)
            throw new InvalidOperationException("PayPal capture details are missing.");

        var capture = captures[0];
        var capturedAmount = capture.GetProperty("amount");
        if (!decimal.TryParse(
                ReadString(capturedAmount, "value"),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out var amount))
            throw new InvalidOperationException("PayPal returned an invalid capture amount.");

        var currency = ReadString(capturedAmount, "currency_code");
        var captureId = ReadString(capture, "id");
        if (!string.Equals(ReadString(capture, "status"), "COMPLETED", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(currency, order.Currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(payment.Currency, order.Currency, StringComparison.OrdinalIgnoreCase) ||
            amount != order.TotalAmount || payment.Amount != order.TotalAmount ||
            string.IsNullOrWhiteSpace(captureId))
            throw new InvalidOperationException("PayPal captured amount, currency, or status does not match the order.");

        await _paymentCompletionService.CompleteAsync(payment, order, "PayPal", captureId, cancellationToken: cancellationToken);
    }

    private async Task<HttpResponseMessage> SendPayPalAsync(
        HttpMethod method,
        string path,
        object? body = null,
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        // .env is loaded after WebApplication.CreateBuilder in Development, so
        // IConfiguration may not contain these values. Fall back to process environment.
        var clientId = _configuration["PayPal:ClientId"]
            ?? Environment.GetEnvironmentVariable("PayPal__ClientId");
        var clientSecret = _configuration["PayPal:ClientSecret"]
            ?? Environment.GetEnvironmentVariable("PayPal__ClientSecret");
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            throw new InvalidOperationException("PayPal credentials are not configured on the API server.");

        var accessToken = await GetAccessTokenAsync(clientId, clientSecret, cancellationToken);
        using var request = new HttpRequestMessage(method, $"{GetApiBaseUrl()}{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(requestId))
            request.Headers.TryAddWithoutValidation("PayPal-Request-Id", requestId);
        if (body != null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("PayPal could not be reached. Check the API server's network connection and try again.", ex);
        }
        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;
            var debugId = response.Headers.TryGetValues("PayPal-Debug-Id", out var debugValues)
                ? debugValues.FirstOrDefault()
                : null;
            var errorBody = await response.Content.ReadAsStringAsync();
            response.Dispose();

            // Keep provider diagnostics server-side. Do not return raw provider details
            // to the browser or include credentials/tokens in logs.
            const int maxDiagnosticLength = 3000;
            if (errorBody.Length > maxDiagnosticLength)
                errorBody = errorBody[..maxDiagnosticLength];

            var diagnostic = string.IsNullOrWhiteSpace(debugId) ? string.Empty : $" PayPal-Debug-Id: {debugId}.";
            string? providerErrorName = null;
            try
            {
                using var errorDocument = JsonDocument.Parse(errorBody);
                providerErrorName = ReadString(errorDocument.RootElement, "name");
            }
            catch (JsonException)
            {
                // Preserve the raw provider diagnostic without treating malformed JSON as a typed error.
            }

            throw new PayPalApiException(
                responseStatusCode: (HttpStatusCode)statusCode,
                providerErrorName,
                $"PayPal API request failed with HTTP {statusCode}.{diagnostic} Provider response: {errorBody}");
        }

        return response;
    }

    private sealed class PayPalApiException(
        HttpStatusCode statusCode,
        string? providerErrorName,
        string message) : InvalidOperationException(message)
    {
        public HttpStatusCode StatusCode { get; } = statusCode;
        public string? ProviderErrorName { get; } = providerErrorName;
    }

    private async Task<string> GetAccessTokenAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{GetApiBaseUrl()}/v1/oauth2/token");
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        request.Content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("grant_type", "client_credentials")
        });

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("PayPal could not be reached. Check the API server's network connection and try again.", ex);
        }
        using (response)
        {
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("PayPal authentication failed. Check the API server credentials.");

        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return ReadString(document.RootElement, "access_token")
            ?? throw new InvalidOperationException("PayPal did not return an access token.");
        }
    }

    private string GetApiBaseUrl()
    {
        var environment = _configuration["PayPal:Environment"]
            ?? Environment.GetEnvironmentVariable("PayPal__Environment");

        return environment?.Trim().ToLowerInvariant() switch
        {
            "sandbox" => "https://api-m.sandbox.paypal.com",
            "live" => "https://api-m.paypal.com",
            null or "" => throw new InvalidOperationException("PayPal:Environment must be explicitly configured as Sandbox or Live."),
            _ => throw new InvalidOperationException("PayPal:Environment must be either Sandbox or Live.")
        };
    }

    private static void EnsureUserOwnsOrder(Order order, int userId)
    {
        if (order.UserId != userId)
            throw new UnauthorizedAccessException("You are not authorized to pay for this order.");
    }

    private static void EnsureOrderPayable(Order order)
    {
        var isApprovedB2bOrder = order.EnquiryId.HasValue &&
            (string.Equals(order.Status, "Approved", StringComparison.OrdinalIgnoreCase) ||
             (string.Equals(order.Status, "Pending", StringComparison.OrdinalIgnoreCase) && order.ApprovedAtUtc.HasValue));
        if (order.EnquiryId.HasValue ? !isApprovedB2bOrder : !string.Equals(order.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only approved unpaid orders can be paid.");
        if (order.EnquiryId.HasValue && !order.ApprovedAtUtc.HasValue)
            throw new InvalidOperationException("This order has no final admin approval timestamp.");
        if (!string.Equals(order.Currency, "USD", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only USD payments are supported.");
        if (order.TotalAmount < 200m)
            throw new InvalidOperationException("Minimum order value is $200 USD.");
        if (order.Items == null || order.Items.Count == 0)
            throw new InvalidOperationException("Order has no items.");
    }

    private static string FormatAmount(decimal amount) =>
        amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string? FindApprovalUrl(JsonElement root)
    {
        if (!root.TryGetProperty("links", out var links) || links.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var link in links.EnumerateArray())
        {
            var rel = ReadString(link, "rel");
            if (rel is "approve" or "payer-action")
            {
                var href = ReadString(link, "href");
                return Uri.TryCreate(href, UriKind.Absolute, out var uri) &&
                       uri.Scheme == Uri.UriSchemeHttps &&
                       (uri.Host.Equals("paypal.com", StringComparison.OrdinalIgnoreCase) ||
                        uri.Host.EndsWith(".paypal.com", StringComparison.OrdinalIgnoreCase))
                    ? href
                    : null;
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
