using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RashePharma.Application.DTOs.Orders;
using RashePharma.Application.Exceptions;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class OrdersController : ControllerBase
{
    private readonly IOrderService _orderService;

    public OrdersController(IOrderService orderService)
    {
        _orderService = orderService;
    }


    // =========================================================
    // Get Current User's Orders
    // =========================================================

    [HttpGet("my-orders")]
    public async Task<ActionResult<List<OrderListDto>>> GetMyOrders()
    {
        var userId = GetCurrentUserId();

        if (userId == null)
            return Unauthorized();

        var orders = await _orderService.GetMyOrdersAsync(userId.Value);

        return Ok(orders);
    }


    // =========================================================
// Get All Orders
// Admin Only
// =========================================================

[Authorize(Roles = "Admin")]
[HttpGet("admin")]
public async Task<ActionResult<List<OrderListDto>>> GetAllOrders()
{
    var orders = await _orderService.GetAllOrdersAsync();

    return Ok(orders);
}


[Authorize(Roles = "Admin")]
[HttpPost("admin/enquiries/{enquiryId:int}/approve")]
public async Task<ActionResult<OrderDetailsDto>> ApproveEnquiry(int enquiryId)
{
    try
    {
        var order = await _orderService.ApproveEnquiryAsync(enquiryId);
        if (order == null)
            return NotFound(new { message = "Enquiry not found." });

        return Ok(order);
    }
    catch (InvalidOperationException ex)
    {
        return BadRequest(new { message = ex.Message });
    }
}

[Authorize(Roles = "Admin")]
[HttpGet("admin/{id:int}")]
public async Task<ActionResult<OrderDetailsDto>> GetAdminOrderById(int id)
{
    var order = await _orderService.GetAdminOrderByIdAsync(id);

    if (order == null)
        return NotFound(new { message = "Order not found." });

    return Ok(order);
}


    // =========================================================
    // Get Current User's Order Details
    // =========================================================

    [HttpGet("{id:int}")]
    public async Task<ActionResult<OrderDetailsDto>> GetById(
        int id)
    {
        var userId = GetCurrentUserId();

        if (userId == null)
            return Unauthorized();

        var order = await _orderService.GetByIdAsync(
            id,
            userId.Value);

        if (order == null)
            return NotFound();

        return Ok(order);
    }


    // =========================================================
    // Get Current User's Order By Order Number
    // =========================================================

    [HttpGet("number/{orderNumber}")]
    public async Task<ActionResult<OrderDetailsDto>> GetByOrderNumber(
        string orderNumber)
    {
        var userId = GetCurrentUserId();

        if (userId == null)
            return Unauthorized();

        var order = await _orderService.GetByOrderNumberAsync(
            orderNumber,
            userId.Value);

        if (order == null)
            return NotFound();

        return Ok(order);
    }


    // =========================================================
    // Create Order For Current User
    // =========================================================

    [HttpPost]
    public async Task<ActionResult<OrderDetailsDto>> Create(
        [FromBody] CreateOrderDto dto,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey)
    {
        var userId = GetCurrentUserId();
        if (userId == null)
            return Unauthorized();

        if (string.IsNullOrWhiteSpace(idempotencyKey) ||
            idempotencyKey.Length > 128 ||
            idempotencyKey.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
        {
            return BadRequest(new
            {
                message = "A valid Idempotency-Key header (1-128 non-whitespace characters) is required."
            });
        }

        try
        {
            var order = await _orderService.CreateAsync(
                userId.Value,
                dto,
                idempotencyKey.Trim());
            return Ok(order);
        }
        catch (IdempotencyConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }


    // =========================================================
    // Update Order Status
    // Admin Only
    // =========================================================

    [Authorize(Roles = "Admin")]
    [HttpPatch("{id:int}/status")]
    public async Task<IActionResult> UpdateStatus(
        int id,
        UpdateOrderStatusDto dto)
    {
        try
        {
            var updated = await _orderService.UpdateStatusAsync(id, dto);

            if (!updated)
                return NotFound();

            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }


    // =========================================================
    // Helper
    // =========================================================

    private int? GetCurrentUserId()
    {
        var userIdClaim = User.FindFirst(
            ClaimTypes.NameIdentifier);

        if (userIdClaim == null)
            return null;

        if (!int.TryParse(
                userIdClaim.Value,
                out var userId))
        {
            return null;
        }

        return userId;
    }
}