using RashePharma.Domain.Entities;

namespace RashePharma.Application.Interfaces.Repositories;

public interface IOrderRepository
{
    Task<List<Order>> GetByUserIdAsync(int userId);

    Task<Order?> GetByIdAsync(int id);


    // Admin - get all orders
    Task<List<Order>> GetAllAsync();

    Task<Order?> GetByIdForAdminAsync(int id);

    Task<Order?> GetByOrderNumberAsync(string orderNumber);

    Task<Order?> GetByEnquiryIdAsync(int enquiryId);

    Task<Order?> GetByUserIdAndIdempotencyKeyAsync(int userId, string idempotencyKey);

    Task AddAsync(Order order);

    Task UpdateAsync(Order order);

    Task AddStatusHistoryAsync(OrderStatusHistory history);

    Task<int> GetTotalCountAsync();
}