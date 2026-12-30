using Microsoft.EntityFrameworkCore;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;

namespace RashePharma.Infrastructure.Repositories;

public class CartRepository : ICartRepository
{
    private readonly ApplicationDbContext _context;

    public CartRepository(ApplicationDbContext context) => _context = context;

    public async Task<Cart?> GetByUserIdAsync(int userId) =>
        await _context.Carts
            .Include(c => c.Items)
                .ThenInclude(i => i.ProductVariant)
                    .ThenInclude(v => v.Product)
                        .ThenInclude(p => p.Images)
            .FirstOrDefaultAsync(c => c.UserId == userId);

    public async Task<Cart?> GetByIdAsync(int id) =>
        await _context.Carts
            .Include(c => c.Items)
                .ThenInclude(i => i.ProductVariant)
                    .ThenInclude(v => v.Product)
                        .ThenInclude(p => p.Images)
            .FirstOrDefaultAsync(c => c.Id == id);

    public async Task AddAsync(Cart cart) => await _context.Carts.AddAsync(cart);

    public Task UpdateAsync(Cart cart)
    {
        _context.Carts.Update(cart);
        return Task.CompletedTask;
    }

    public async Task<CartItem?> GetItemAsync(int cartId, int productVariantId) =>
        await _context.CartItems.FirstOrDefaultAsync(item =>
            item.CartId == cartId && item.ProductVariantId == productVariantId);

    public async Task AddItemAsync(CartItem item) => await _context.CartItems.AddAsync(item);

    public Task UpdateItemAsync(CartItem item)
    {
        _context.CartItems.Update(item);
        return Task.CompletedTask;
    }

    public Task RemoveItemAsync(CartItem item)
    {
        _context.CartItems.Remove(item);
        return Task.CompletedTask;
    }

    public async Task ClearItemsAsync(int cartId)
    {
        var items = await _context.CartItems
            .Where(item => item.CartId == cartId)
            .ToListAsync();
        _context.CartItems.RemoveRange(items);
    }

    public async Task<int> RemoveSubmittedItemsAsync(
        int cartId,
        IReadOnlyCollection<(int ProductVariantId, int Quantity)> submittedItems)
    {
        ArgumentNullException.ThrowIfNull(submittedItems);
        var removedCount = 0;

        foreach (var submittedItem in submittedItems)
        {
            if (submittedItem.ProductVariantId <= 0 || submittedItem.Quantity <= 0)
                continue;

            removedCount += await _context.CartItems
                .Where(item =>
                    item.CartId == cartId &&
                    item.ProductVariantId == submittedItem.ProductVariantId &&
                    item.Quantity == submittedItem.Quantity)
                .ExecuteDeleteAsync();
        }

        return removedCount;
    }

    public async Task<int> RemoveSubmittedItemsAsync(
        int cartId,
        IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)> submittedItems)
    {
        ArgumentNullException.ThrowIfNull(submittedItems);
        var removedCount = 0;

        foreach (var submittedItem in submittedItems)
        {
            if (submittedItem.CartItemId <= 0 || submittedItem.ProductVariantId <= 0 || submittedItem.Quantity <= 0)
                continue;

            // Quantity is part of the delete predicate: a concurrently
            // increased/decreased cart line must not be removed.
            removedCount += await _context.CartItems
                .Where(item =>
                    item.Id == submittedItem.CartItemId &&
                    item.CartId == cartId &&
                    item.ProductVariantId == submittedItem.ProductVariantId &&
                    item.Quantity == submittedItem.Quantity)
                .ExecuteDeleteAsync();
        }

        return removedCount;
    }
}