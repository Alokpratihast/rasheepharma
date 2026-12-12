using RashePharma.Application.DTOs.CustomerEnquiries;

namespace RashePharma.Application.Interfaces.Repositories;

public interface ICustomerEnquiryReadRepository
{
    Task<CustomerEnquiryListItemDto?> GetByIdAsync(
        int userId,
        int enquiryId,
        CancellationToken cancellationToken = default);

    Task<CustomerEnquiryPageDto> GetPageAsync(
        int userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
}