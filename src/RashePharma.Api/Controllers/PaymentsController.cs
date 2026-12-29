using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RashePharma.Application.DTOs.Payments;
using RashePharma.Application.Interfaces.Services;
using System.Security.Claims;

namespace RashePharma.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class PaymentsController : ControllerBase
{
    private readonly IPayPalPaymentService _payPalPaymentService;
    private readonly IPaymentProviderResolver _paymentProviderResolver;
    private readonly ILogger<PaymentsController> _logger;

    public PaymentsController(
        IPayPalPaymentService payPalPaymentService,
        IPaymentProviderResolver paymentProviderResolver,
        ILogger<PaymentsController> logger)
    {
        _payPalPaymentService = payPalPaymentService;
        _paymentProviderResolver = paymentProviderResolver;
        _logger = logger;
    }


    [HttpPost("paypal/create-order")]
    public async Task<IActionResult> CreatePayPalOrder(
        [FromBody] CreatePayPalOrderRequest request)
    {
        var userId = GetCurrentUserId();
        if (userId == null)
            return Unauthorized();

        try
        {
            var provider = _paymentProviderResolver.GetRequired("PayPal");
            return Ok(await provider.CreateCheckoutAsync(
                new PaymentCheckoutRequest(userId.Value, request.OrderId)));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                message = ex.Message
            });
        }
    }

    [HttpPost("paypal/capture")]
    public async Task<IActionResult> CapturePayPalOrder(
        [FromBody] CapturePayPalOrderRequest request)
    {
        var userId = GetCurrentUserId();
        if (userId == null)
            return Unauthorized();

        try
        {
            var provider = _paymentProviderResolver.GetRequired("PayPal");
            return Ok(await provider.CaptureAsync(
                new PaymentCaptureRequest(userId.Value, request.PayPalOrderId)));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [AllowAnonymous]
    [HttpPost("paypal/webhook")]
    public async Task<IActionResult> PayPalWebhook()
    {
        using var reader = new StreamReader(Request.Body);
        var json = await reader.ReadToEndAsync(HttpContext.RequestAborted);
        var headers = Request.Headers.ToDictionary(
            header => header.Key,
            header => header.Value.ToString(),
            StringComparer.OrdinalIgnoreCase);

        try
        {
            await _payPalPaymentService.HandleWebhookAsync(json, headers, HttpContext.RequestAborted);
            return Ok();
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("signature", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("headers are missing", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("payload is empty", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            // Keep detailed diagnostics in server logs; never expose provider internals to callers.
            _logger.LogError(ex, "PayPal webhook processing failed. EventId: {EventId}",
                TryGetPayPalEventId(json));
            // Return 5xx for transient/provider/database failures so PayPal retries delivery.
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }


    private static string? TryGetPayPalEventId(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("id", out var id) &&
                   id.ValueKind == System.Text.Json.JsonValueKind.String
                ? id.GetString()
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private int? GetCurrentUserId()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(userIdClaim, out var userId) ? userId : null;
    }
}
