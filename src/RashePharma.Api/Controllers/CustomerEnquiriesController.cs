using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RashePharma.Application.DTOs.CustomerEnquiries;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Api.Controllers;

[ApiController]
[Route("api/customer/enquiries")]
[Authorize]
public sealed class CustomerEnquiriesController : ControllerBase
{
    private readonly ICustomerEnquiryService _customerEnquiryService;

    public CustomerEnquiriesController(
        ICustomerEnquiryService customerEnquiryService)
    {
        _customerEnquiryService = customerEnquiryService;
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(CustomerEnquiryListItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<CustomerEnquiryListItemDto>> GetMyEnquiry(
        int id,
        CancellationToken cancellationToken = default)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdValue, out var userId) || userId <= 0)
            return Unauthorized();

        var result = await _customerEnquiryService.GetMyEnquiryAsync(
            userId,
            id,
            cancellationToken);

        return result == null ? NotFound() : Ok(result);
    }

    [HttpGet]
    [ProducesResponseType(typeof(CustomerEnquiryPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<CustomerEnquiryPageDto>> GetMyEnquiries(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdValue, out var userId) || userId <= 0)
            return Unauthorized();

        var result = await _customerEnquiryService.GetMyEnquiriesAsync(
            userId,
            page,
            pageSize,
            cancellationToken);

        return Ok(result);
    }
}