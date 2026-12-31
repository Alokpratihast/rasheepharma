using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RashePharma.Application.DTOs.Admin;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class AdminController : ControllerBase
{
    private readonly IAdminService _adminService;
    private readonly ICustomerDetailsService _customerDetailsService;

    public AdminController(IAdminService adminService, ICustomerDetailsService customerDetailsService)
    {
        _adminService = adminService;
        _customerDetailsService = customerDetailsService;
    }

    [HttpGet("dashboard")]
    public async Task<ActionResult<AdminDashboardDto>> Dashboard()
    {
        var dashboard = await _adminService.GetDashboardAsync();

        return Ok(dashboard);
    }
    [HttpGet("customers")]
    public async Task<ActionResult<CustomerListResponseDto>> GetCustomers([FromQuery] string? search=null,[FromQuery] int page=1,[FromQuery] int pageSize=20,CancellationToken cancellationToken=default)
    { var result=await _customerDetailsService.SearchAsync(search,page,pageSize,cancellationToken);return Ok(result); }
    [HttpGet("customers/{userId:int}")]
    public async Task<ActionResult<CustomerDetailsDto>> GetCustomerDetails(int userId,CancellationToken cancellationToken)
    { var result=await _customerDetailsService.GetDetailsAsync(userId,cancellationToken);return result==null?NotFound(new{message="Registered customer not found."}):Ok(result); }
}