using Microsoft.EntityFrameworkCore;
using RashePharma.Application.DTOs.Orders;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Application.Services;

public class OrderService : IOrderService
{
    private readonly IOrderRepository _orderRepository;
    private readonly ICartRepository _cartRepository;
    private readonly IAddressRepository _addressRepository;
    private readonly IProductVariantRepository _variantRepository;
    private readonly IEnquiryRepository _enquiryRepository;
    private readonly IQuotationRepository _quotationRepository;
    private readonly IPaymentRepository _paymentRepository;
    private readonly IUnitOfWork _unitOfWork;

    public OrderService(
        IOrderRepository orderRepository,
        ICartRepository cartRepository,
        IAddressRepository addressRepository,
        IProductVariantRepository variantRepository,
        IEnquiryRepository enquiryRepository,
        IQuotationRepository quotationRepository,
        IPaymentRepository paymentRepository,
        IUnitOfWork unitOfWork)
    {
        _orderRepository = orderRepository;
        _cartRepository = cartRepository;
        _addressRepository = addressRepository;
        _variantRepository = variantRepository;
        _enquiryRepository = enquiryRepository;
        _quotationRepository = quotationRepository;
        _paymentRepository = paymentRepository;
        _unitOfWork = unitOfWork;
    }

    public async Task<List<OrderListDto>> GetMyOrdersAsync(int userId)
    {
        var orders = await _orderRepository.GetByUserIdAsync(userId);

        return orders.Select(o => new OrderListDto
        {
            Id = o.Id,
            OrderNumber = o.OrderNumber,
            TotalAmount = o.TotalAmount,
            Currency = o.Currency,
            Status = o.Status,
            EnquiryId = o.EnquiryId,
            ApprovedAtUtc = o.ApprovedAtUtc,
            CreatedAt = o.CreatedAt
        }).ToList();
    }

    public async Task<List<OrderListDto>> GetAllOrdersAsync()
    {
        var orders = await _orderRepository.GetAllAsync();

        return orders.Select(o => new OrderListDto
        {
            Id = o.Id,
            OrderNumber = o.OrderNumber,
            TotalAmount = o.TotalAmount,
            Currency = o.Currency,
            Status = o.Status,
            EnquiryId = o.EnquiryId,
            ApprovedAtUtc = o.ApprovedAtUtc,
            CreatedAt = o.CreatedAt
        }).ToList();
    }

    public async Task<OrderDetailsDto?> GetAdminOrderByIdAsync(int id)
    {
        var order = await _orderRepository.GetByIdForAdminAsync(id);

        if (order == null)
            return null;

        return new OrderDetailsDto
        {
            Id = order.Id,
            OrderNumber = order.OrderNumber,
            TotalAmount = order.TotalAmount,
            Currency = order.Currency,
            Status = order.Status,
            EnquiryId = order.EnquiryId,
            ApprovedAtUtc = order.ApprovedAtUtc,

            CustomerId = order.User.Id,
            CustomerName = $"{order.User.FirstName} {order.User.LastName}".Trim(),
            CustomerEmail = order.User.Email,
            CustomerPhone = order.User.PhoneNumber,

            ShippingAddressLine1 = order.ShippingAddressLine1,
            ShippingAddressLine2 = order.ShippingAddressLine2,
            ShippingCity = order.ShippingCity,
            ShippingState = order.ShippingState,
            ShippingPostalCode = order.ShippingPostalCode,
            ShippingCountry = order.ShippingCountry,

            CreatedAt = order.CreatedAt,

            Items = order.Items.Select(item => new OrderItemDto
            {
                Id = item.Id,
                ProductVariantId = item.ProductVariantId,
                ProductName = item.ProductVariant.Product.Name,
                Strength = item.ProductVariant.Strength,
                PackSize = item.ProductVariant.PackSize,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                TotalPrice = item.UnitPrice * item.Quantity
            }).ToList(),

            StatusHistory = order.StatusHistory
                .OrderByDescending(history => history.CreatedAt)
                .Select(history => new OrderStatusHistoryDto
                {
                    Id = history.Id,
                    Status = history.Status,
                    Comment = history.Comment,
                    CreatedAt = history.CreatedAt
                }).ToList()
        };
    }

    public async Task<OrderDetailsDto?> GetByIdAsync(
        int id,
        int userId)
    {
        var order = await _orderRepository.GetByIdAsync(id);

        if (order == null || order.UserId != userId)
            return null;

        return MapToDetailsDto(order);
    }

    public async Task<OrderDetailsDto?> GetByOrderNumberAsync(
        string orderNumber,
        int userId)
    {
        var order = await _orderRepository
            .GetByOrderNumberAsync(orderNumber);

        if (order == null || order.UserId != userId)
            return null;

        return MapToDetailsDto(order);
    }

    public async Task<OrderDetailsDto> CreateAsync(
        int userId,
        CreateOrderDto dto)
    {
        // 1. Get user's cart
        var cart = await _cartRepository
            .GetByUserIdAsync(userId);

        if (cart == null || !cart.Items.Any())
        {
            throw new InvalidOperationException(
                "Cart is empty.");
        }

        // 2. Validate shipping address
        var address = await _addressRepository
            .GetByIdAsync(dto.AddressId);

        if (address == null || address.UserId != userId)
        {
            throw new InvalidOperationException(
                "Invalid shipping address.");
        }

        // 3. Validate all cart items before creating order
        foreach (var cartItem in cart.Items)
        {
            var variant =
                await _variantRepository
                    .GetByIdAsync(cartItem.ProductVariantId);

            if (variant == null)
            {
                throw new InvalidOperationException(
                    $"Product variant {cartItem.ProductVariantId} not found.");
            }

            if (!variant.IsActive)
            {
                throw new InvalidOperationException(
                    $"Product variant {cartItem.ProductVariantId} is not active.");
            }

            if (variant.StockQuantity < cartItem.Quantity)
            {
                throw new InvalidOperationException(
                    $"Insufficient stock for {variant.Product.Name}.");
            }
        }

        // 4. Begin transaction
        await using var transaction =
            await _unitOfWork.BeginTransactionAsync();

        try
        {
            var order = new Order
            {
                UserId = userId,
                OrderNumber = GenerateOrderNumber(),
                Currency = "USD",
                Status = "Pending",

                ShippingAddressLine1 = address.AddressLine1,
                ShippingAddressLine2 = address.AddressLine2,
                ShippingCity = address.City,
                ShippingState = address.State,
                ShippingPostalCode = address.PostalCode,
                ShippingCountry = address.Country
            };

            // 5. Create order items using latest DB price
            foreach (var cartItem in cart.Items)
            {
                var variant =
                    await _variantRepository
                        .GetByIdAsync(cartItem.ProductVariantId);

                if (variant == null)
                {
                    throw new InvalidOperationException(
                        "Product variant not found.");
                }

                var unitPrice = variant.Price;

                var orderItem = new OrderItem
                {
                    ProductVariantId = variant.Id,
                    ProductName = variant.Product.Name,
                    Strength = variant.Strength,
                    PackSize = variant.PackSize,
                    Quantity = cartItem.Quantity,
                    UnitPrice = unitPrice
                };

                order.Items.Add(orderItem);

                order.TotalAmount +=
                    unitPrice * cartItem.Quantity;
            }

            // Minimum order value is $200 USD
            if (order.TotalAmount < 200m)
            {
                throw new InvalidOperationException(
                    "Minimum order value is $200 USD.");
            }

            // 6. Add order
            await _orderRepository.AddAsync(order);

            // 7. Add initial Pending status history
            var history = new OrderStatusHistory
            {
                OrderId = order.Id,
                Status = "Pending",
                Comment = "Order created."
            };

            // Order ID is generated after SaveChanges,
            // so save the order first.
            await _unitOfWork.SaveChangesAsync();

            history.OrderId = order.Id;

            await _orderRepository
                .AddStatusHistoryAsync(history);

            
            
            await _unitOfWork.SaveChangesAsync();

            // 10. Commit transaction
            await transaction.CommitAsync();

            return MapToDetailsDto(order);
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<OrderDetailsDto?> ApproveEnquiryAsync(int enquiryId)
    {
        var existingOrder = await _orderRepository.GetByEnquiryIdAsync(enquiryId);
        if (existingOrder != null)
            return MapToDetailsDto(existingOrder);

        var enquiry = await _enquiryRepository.GetByIdAsync(enquiryId)
            ?? throw new InvalidOperationException("Enquiry not found.");

        if (!enquiry.UserId.HasValue)
            throw new InvalidOperationException("Only enquiries submitted by registered customers can be converted to orders.");

        if (!string.Equals(enquiry.Status, "Approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Approve the enquiry before creating the final order.");

        if (string.IsNullOrWhiteSpace(enquiry.ShippingAddressLine1) ||
            string.IsNullOrWhiteSpace(enquiry.ShippingCity) ||
            string.IsNullOrWhiteSpace(enquiry.ShippingPostalCode) ||
            string.IsNullOrWhiteSpace(enquiry.ShippingCountry))
            throw new InvalidOperationException("The enquiry does not contain a complete delivery address.");

        var quotations = await _quotationRepository.GetByEnquiryIdAsync(enquiryId);
        var quotation = quotations.SingleOrDefault()
            ?? throw new InvalidOperationException("Create a quotation before approving this enquiry.");

        if (!string.Equals(quotation.Status, "Sent", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only a sent quotation can be approved.");

        if (quotation.ValidUntil <= DateTime.UtcNow)
            throw new InvalidOperationException("The quotation has expired.");

        if (!string.Equals(quotation.Currency, "USD", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("PayPal checkout currently supports USD only. Set the quotation currency to USD before approval.");

        if (quotation.Items == null || quotation.Items.Count == 0)
            throw new InvalidOperationException("The quotation has no items.");

        var total = quotation.Items.Sum(item => item.UnitPrice * item.Quantity);
        if (total != quotation.TotalAmount)
            throw new InvalidOperationException("Quotation total does not match its item totals.");

        if (total < 200m)
            throw new InvalidOperationException("Minimum order value is $200 USD.");

        foreach (var item in quotation.Items)
        {
            var variant = await _variantRepository.GetByIdAsync(item.ProductVariantId);
            if (variant == null || !variant.IsActive || variant.Product == null || !variant.Product.IsActive)
                throw new InvalidOperationException($"Product variant {item.ProductVariantId} is no longer available.");
            if (variant.StockQuantity < item.Quantity)
                throw new InvalidOperationException($"Insufficient stock for {variant.Product.Name}.");
        }

        await using var transaction = await _unitOfWork.BeginTransactionAsync();
        try
        {
            var now = DateTime.UtcNow;
            var order = new Order
            {
                UserId = enquiry.UserId.Value,
                EnquiryId = enquiry.Id,
                ApprovedAtUtc = now,
                OrderNumber = GenerateOrderNumber(),
                Currency = quotation.Currency,
                TotalAmount = total,
                Status = "Approved",
                ShippingAddressLine1 = enquiry.ShippingAddressLine1,
                ShippingAddressLine2 = enquiry.ShippingAddressLine2,
                ShippingCity = enquiry.ShippingCity,
                ShippingState = enquiry.ShippingState,
                ShippingPostalCode = enquiry.ShippingPostalCode,
                ShippingCountry = enquiry.ShippingCountry
            };

            foreach (var item in quotation.Items)
            {
                var variant = await _variantRepository.GetByIdAsync(item.ProductVariantId)
                    ?? throw new InvalidOperationException($"Product variant {item.ProductVariantId} not found.");
                order.Items.Add(new OrderItem
                {
                    ProductVariantId = variant.Id,
                    ProductName = variant.Product.Name,
                    Strength = variant.Strength,
                    PackSize = variant.PackSize,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice
                });
            }

            await _orderRepository.AddAsync(order);
            await _unitOfWork.SaveChangesAsync();

            await _orderRepository.AddStatusHistoryAsync(new OrderStatusHistory
            {
                OrderId = order.Id,
                Status = "Approved",
                Comment = $"Final order approved from enquiry {enquiry.EnquiryNumber} and quotation {quotation.QuoteNumber}."
            });

            enquiry.Status = "Approved";
            enquiry.UpdatedAt = now;
            quotation.Status = "Accepted";
            quotation.UpdatedAt = now;
            await _enquiryRepository.UpdateAsync(enquiry);
            await _quotationRepository.UpdateAsync(quotation);
            await _unitOfWork.SaveChangesAsync();
            await transaction.CommitAsync();

            return await GetAdminOrderByIdAsync(order.Id);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync();

            // The unique filtered index on Orders.EnquiryId is the final
            // concurrency guard. If another request won the approval race,
            // return that committed order instead of surfacing a 500.
            var concurrentlyCreatedOrder =
                await _orderRepository.GetByEnquiryIdAsync(enquiryId);

            if (concurrentlyCreatedOrder != null)
                return MapToDetailsDto(concurrentlyCreatedOrder);

            throw;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<bool> UpdateStatusAsync(
        int id,
        UpdateOrderStatusDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var order = await _orderRepository.GetByIdAsync(id);

        if (order == null)
            return false;

        var requestedStatus = dto.Status?.Trim();
        if (string.IsNullOrWhiteSpace(requestedStatus))
            throw new InvalidOperationException("Order status is required.");

        // Payment completion is a financial state and can only be set by a
        // verified payment provider flow, never by an administrator status edit.
        if (string.Equals(requestedStatus, "Paid", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Paid status can only be set by a verified payment provider flow.");

        var allowedStatuses = new[]
        {
            "Pending", "Approved", "Processing", "Shipped", "Delivered", "Completed", "Cancelled"
        };
        var canonicalStatus = allowedStatuses.FirstOrDefault(
            status => string.Equals(status, requestedStatus, StringComparison.OrdinalIgnoreCase));

        if (canonicalStatus == null)
            throw new InvalidOperationException($"Invalid order status '{requestedStatus}'.");

        var allowedTransitions = order.Status.ToLowerInvariant() switch
        {
            // Legacy B2B orders were created as Pending with ApprovedAtUtc.
            // Allow those already-approved records to be normalized to Approved.
            "pending" => order.EnquiryId.HasValue && order.ApprovedAtUtc.HasValue
                ? new[] { "Approved", "Cancelled" }
                : new[] { "Cancelled" },
            "approved" => new[] { "Cancelled" },
            "paid" => new[] { "Processing" },
            "processing" => new[] { "Shipped" },
            "shipped" => new[] { "Delivered" },
            "delivered" => new[] { "Completed" },
            _ => Array.Empty<string>()
        };

        if (string.Equals(canonicalStatus, "Cancelled", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(order.Status, "Pending", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(order.Status, "Approved", StringComparison.OrdinalIgnoreCase)))
        {
            var activePayment =
                await _paymentRepository.GetActiveCheckoutByOrderIdAsync(order.Id);

            if (activePayment != null)
            {
                throw new InvalidOperationException(
                    "This order cannot be cancelled while a payment attempt is active.");
            }
        }

        if (!allowedTransitions.Contains(canonicalStatus, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Order status cannot transition from '{order.Status}' to '{canonicalStatus}'.");

        order.Status = canonicalStatus;
        order.UpdatedAt = DateTime.UtcNow;

        await _orderRepository.UpdateAsync(order);

        var history = new OrderStatusHistory
        {
            OrderId = order.Id,
            Status = canonicalStatus,
            Comment = dto.Comment
        };

        await _orderRepository.AddStatusHistoryAsync(history);

        await _unitOfWork.SaveChangesAsync();

        return true;
    }

    private static string GenerateOrderNumber()
    {
        // Timestamp supports operations lookup; random suffix prevents
        // collisions when approvals happen in the same millisecond.
        // 64 bits of random entropy plus the unique database index
        // provide strong collision protection under concurrent approvals.
        var suffix = Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();
        return $"ORD-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{suffix}";
    }

    private static OrderDetailsDto MapToDetailsDto(Order order)
    {
        return new OrderDetailsDto
        {
            Id = order.Id,
            OrderNumber = order.OrderNumber,
            TotalAmount = order.TotalAmount,
            Currency = order.Currency,
            Status = order.Status,
            EnquiryId = order.EnquiryId,
            ApprovedAtUtc = order.ApprovedAtUtc,

            ShippingAddressLine1 = order.ShippingAddressLine1,
            ShippingAddressLine2 = order.ShippingAddressLine2,
            ShippingCity = order.ShippingCity,
            ShippingState = order.ShippingState,
            ShippingPostalCode = order.ShippingPostalCode,
            ShippingCountry = order.ShippingCountry,

            CreatedAt = order.CreatedAt,

            Items = order.Items.Select(item => new OrderItemDto
            {
                Id = item.Id,
                ProductVariantId = item.ProductVariantId,
                ProductName = item.ProductName,
                Strength = item.Strength,
                PackSize = item.PackSize,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                TotalPrice = item.UnitPrice * item.Quantity
            }).ToList(),

            StatusHistory = order.StatusHistory
                .OrderByDescending(h => h.CreatedAt)
                .Select(h => new OrderStatusHistoryDto
                {
                    Id = h.Id,
                    Status = h.Status,
                    Comment = h.Comment,
                    CreatedAt = h.CreatedAt
                }).ToList()
        };
    }
}
