using RashePharma.Application.DTOs.CustomerEnquiries;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Application.Services;

public sealed class CustomerEnquiryService : ICustomerEnquiryService
{
    private const int DefaultPageSize = 10;
    private const int MaximumPageSize = 50;
    private readonly ICustomerEnquiryReadRepository _repository;

    public CustomerEnquiryService(ICustomerEnquiryReadRepository repository)
    {
        _repository = repository;
    }

    public Task<CustomerEnquiryListItemDto?> GetMyEnquiryAsync(
        int userId,
        int enquiryId,
        CancellationToken cancellationToken = default)
    {
        if (userId <= 0 || enquiryId <= 0)
            return Task.FromResult<CustomerEnquiryListItemDto?>(null);

        return _repository.GetByIdAsync(userId, enquiryId, cancellationToken);
    }

    public Task<CustomerEnquiryPageDto> GetMyEnquiriesAsync(
        int userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            throw new ArgumentOutOfRangeException(nameof(userId));

        var normalizedPage = Math.Max(1, page);
        var normalizedPageSize = pageSize <= 0
            ? DefaultPageSize
            : Math.Min(pageSize, MaximumPageSize);

        return _repository.GetPageAsync(
            userId,
            normalizedPage,
            normalizedPageSize,
            cancellationToken);
    }
}