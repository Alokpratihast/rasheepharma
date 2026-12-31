using RashePharma.Domain.Entities;
namespace RashePharma.Application.Interfaces.Repositories;
public interface ICustomerDetailsRepository
{
 Task<(IReadOnlyList<User> Items,int TotalCount)> SearchRegisteredCustomersAsync(string? search,int page,int pageSize,CancellationToken cancellationToken=default);
 Task<User?> GetRegisteredCustomerAsync(int userId,CancellationToken cancellationToken=default);
 Task<List<Order>> GetCustomerOrdersAsync(int userId,CancellationToken cancellationToken=default);
 Task<List<Enquiry>> GetCustomerEnquiriesAsync(int userId,CancellationToken cancellationToken=default);
 Task<List<Quotation>> GetCustomerQuotationsAsync(int userId,CancellationToken cancellationToken=default);
}