using RashePharma.Application.DTOs.CustomerEnquiries;

namespace RashePharma.Application.Interfaces.Repositories;

public interface ICustomerEnquiryReadRepository
{
    Task<CustomerEnquiryPageDto> GetPageAsync(
        int userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
}