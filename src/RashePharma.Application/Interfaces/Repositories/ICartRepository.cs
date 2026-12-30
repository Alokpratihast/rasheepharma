using RashePharma.Domain.Entities;

namespace RashePharma.Application.Interfaces.Repositories;

public interface ICartRepository
{
    Task<Cart?> GetByUserIdAsync(int userId);
    Task<Cart?> GetByIdAsync(int id);
    Task AddAsync(Cart cart);
    Task UpdateAsync(Cart cart);
    Task<CartItem?> GetItemAsync(int cartId, int productVariantId);
    Task AddItemAsync(CartItem item);
    Task UpdateItemAsync(CartItem item);
    Task RemoveItemAsync(CartItem item);
    Task ClearItemsAsync(int cartId);

    /// <summary>
    /// Removes only submitted cart lines whose quantities have not changed
    /// since checkout captured them. Newly added or concurrently changed
    /// lines remain in the cart.
    /// </summary>
    Task<int> RemoveSubmittedItemsAsync(
        int cartId,
        IReadOnlyCollection<(int ProductVariantId, int Quantity)> submittedItems);

    Task<int> RemoveSubmittedItemsAsync(
        int cartId,
        IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)> submittedItems);
}