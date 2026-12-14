using RashePharma.Application.DTOs.CustomerEnquiries;

namespace RashePharma.Application.Interfaces.Services;

public interface ICustomerEnquiryService
{
    Task<CustomerEnquiryListItemDto?> GetMyEnquiryAsync(
        int userId,
        int enquiryId,
        CancellationToken cancellationToken = default);

    Task<CustomerEnquiryPageDto> GetMyEnquiriesAsync(
        int userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
}