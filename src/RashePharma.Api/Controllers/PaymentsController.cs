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
    private readonly IPaymentService _paymentService;
    private readonly IPayPalPaymentService _payPalPaymentService;

    public PaymentsController(
        IPaymentService paymentService,
        IPayPalPaymentService payPalPaymentService)
    {
        _paymentService = paymentService;
        _payPalPaymentService = payPalPaymentService;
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
            return Ok(await _payPalPaymentService.CreateOrderAsync(userId.Value, request.OrderId));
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
            return Ok(await _payPalPaymentService.CaptureOrderAsync(userId.Value, request.PayPalOrderId));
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
    [HttpPost("webhook")]
    public async Task<IActionResult> StripeWebhook()
    {
        using var reader = new StreamReader(Request.Body);

        var json = await reader.ReadToEndAsync();

        var stripeSignature =
            Request.Headers["Stripe-Signature"].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(stripeSignature))
        {
            return BadRequest("Missing Stripe-Signature header.");
        }

        try
        {
            await _paymentService.HandleWebhookAsync(
                json,
                stripeSignature);

            return Ok();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                message = ex.Message
            });
        }
    }

    private int? GetCurrentUserId()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(userIdClaim, out var userId) ? userId : null;
    }
}
