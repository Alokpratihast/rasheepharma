using RashePharma.Application.DTOs.Admin;
namespace RashePharma.Application.Interfaces.Services;
public interface ICustomerDetailsService { Task<CustomerListResponseDto> SearchAsync(string? search,int page,int pageSize,CancellationToken cancellationToken=default); Task<CustomerDetailsDto?> GetDetailsAsync(int userId,CancellationToken cancellationToken=default); }