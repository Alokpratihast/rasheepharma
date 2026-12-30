using System.Security.Cryptography;
using System.Text;
using Moq;
using RashePharma.Application.DTOs.Orders;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class DirectPurchaseOrderIdempotencyTests
{
    [Fact]
    public async Task CreateAsync_WhenSameKeyAndPayloadAreRetried_ReturnsExistingOrderWithoutTouchingCart()
    {
        var harness = CreateHarness();
        var existingOrder = new Order
        {
            Id = 91,
            UserId = 42,
            IdempotencyKey = "checkout-attempt-1",
            IdempotencyRequestHash = RequestHash(10)
        };
        harness.OrderRepository
            .Setup(repository => repository.GetByUserIdAndIdempotencyKeyAsync(42, "checkout-attempt-1"))
            .ReturnsAsync(existingOrder);

        var result = await harness.Service.CreateAsync(
            42,
            new CreateOrderDto { AddressId = 10 },
            "checkout-attempt-1");

        Assert.Equal(91, result.Id);
        harness.CartRepository.Verify(repository => repository.GetByUserIdAsync(It.IsAny<int>()), Times.Never);
        harness.UnitOfWork.Verify(unit => unit.BeginTransactionAsync(), Times.Never);
        harness.OrderRepository.Verify(repository => repository.AddAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WhenKeyIsReusedWithDifferentPayload_RejectsRequest()
    {
        var harness = CreateHarness();
        harness.OrderRepository
            .Setup(repository => repository.GetByUserIdAndIdempotencyKeyAsync(42, "checkout-attempt-1"))
            .ReturnsAsync(new Order
            {
                Id = 91,
                UserId = 42,
                IdempotencyKey = "checkout-attempt-1",
                IdempotencyRequestHash = RequestHash(10)
            });

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            harness.Service.CreateAsync(
                42,
                new CreateOrderDto { AddressId = 11 },
                "checkout-attempt-1"));

        harness.CartRepository.Verify(repository => repository.GetByUserIdAsync(It.IsAny<int>()), Times.Never);
        harness.UnitOfWork.Verify(unit => unit.BeginTransactionAsync(), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WhenConcurrentRequestWinsUniqueKeyRace_ReturnsCommittedOrder()
    {
        var harness = CreateHarness();
        harness.CartRepository
            .Setup(repository => repository.GetByUserIdAsync(42))
            .ReturnsAsync(new Cart
            {
                Id = 7,
                UserId = 42,
                Items = [new CartItem { Id = 77, CartId = 7, ProductVariantId = 55, Quantity = 2 }]
            });
        harness.AddressRepository
            .Setup(repository => repository.GetByIdAsync(It.IsAny<int>()))
            .ReturnsAsync((int addressId) => new Address
            {
                Id = addressId,
                UserId = 42,
                AddressLine1 = "10 Test Street",
                City = "Bhopal",
                PostalCode = "462001",
                Country = "India"
            });
        harness.VariantRepository
            .Setup(repository => repository.GetByIdAsync(55))
            .ReturnsAsync(new ProductVariant
            {
                Id = 55,
                IsActive = true,
                StockQuantity = 10,
                Price = 100m,
                Strength = "500 mg",
                PackSize = "10 tablets",
                Product = new Product { Id = 5, Name = "Test Product", IsActive = true }
            });

        var committedOrder = new Order
        {
            Id = 456,
            UserId = 42,
            IdempotencyKey = "checkout-concurrent-retry",
            IdempotencyRequestHash = RequestHash(10),
            Status = "Pending"
        };

        harness.OrderRepository
            .SetupSequence(repository => repository.GetByUserIdAndIdempotencyKeyAsync(
                42, "checkout-concurrent-retry"))
            .ReturnsAsync((Order?)null) // Initial lookup
            .ReturnsAsync((Order?)null) // Lookup inside the transaction
            .ReturnsAsync(committedOrder); // Another request committed first

        // Models the unique database index rejecting the losing insert at SaveChanges.
        harness.UnitOfWork
            .Setup(unit => unit.SaveChangesAsync())
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateException(
                "A concurrent request already inserted this idempotency key."));

        var result = await harness.Service.CreateAsync(
            42,
            new CreateOrderDto { AddressId = 10 },
            "checkout-concurrent-retry");

        Assert.Equal(committedOrder.Id, result.Id);
        Assert.Equal("Pending", result.Status);
        Assert.Null(result.EnquiryId);
        harness.OrderRepository.Verify(repository => repository.AddAsync(It.IsAny<Order>()), Times.Once);
        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Once);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WhenConcurrentWinnerUsedSameKeyWithDifferentPayload_RejectsRequest()
    {
        var harness = CreateHarness();
        harness.CartRepository
            .Setup(repository => repository.GetByUserIdAsync(42))
            .ReturnsAsync(new Cart
            {
                Id = 7,
                UserId = 42,
                Items = [new CartItem { Id = 77, CartId = 7, ProductVariantId = 55, Quantity = 2 }]
            });
        harness.AddressRepository
            .Setup(repository => repository.GetByIdAsync(It.IsAny<int>()))
            .ReturnsAsync((int addressId) => new Address
            {
                Id = addressId,
                UserId = 42,
                AddressLine1 = "10 Test Street",
                City = "Bhopal",
                PostalCode = "462001",
                Country = "India"
            });
        harness.VariantRepository
            .Setup(repository => repository.GetByIdAsync(55))
            .ReturnsAsync(new ProductVariant
            {
                Id = 55,
                IsActive = true,
                StockQuantity = 10,
                Price = 100m,
                Strength = "500 mg",
                PackSize = "10 tablets",
                Product = new Product { Id = 5, Name = "Test Product", IsActive = true }
            });

        var committedOrder = new Order
        {
            Id = 457,
            UserId = 42,
            IdempotencyKey = "checkout-concurrent-conflict",
            IdempotencyRequestHash = RequestHash(10),
            Status = "Pending"
        };

        harness.OrderRepository
            .SetupSequence(repository => repository.GetByUserIdAndIdempotencyKeyAsync(
                42, "checkout-concurrent-conflict"))
            .ReturnsAsync((Order?)null)
            .ReturnsAsync((Order?)null)
            .ReturnsAsync(committedOrder);

        harness.UnitOfWork
            .Setup(unit => unit.SaveChangesAsync())
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateException(
                "A concurrent request already inserted this idempotency key."));

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            harness.Service.CreateAsync(
                42,
                new CreateOrderDto { AddressId = 11 },
                "checkout-concurrent-conflict"));

        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Once);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_CreatesOrderAndRemovesOnlyTheCapturedCartRow()
    {
        var harness = CreateHarness();
        var cart = new Cart
        {
            Id = 7,
            UserId = 42,
            Items =
            [
                new CartItem
                {
                    Id = 77,
                    CartId = 7,
                    ProductVariantId = 55,
                    Quantity = 2
                }
            ]
        };
        harness.CartRepository
            .Setup(repository => repository.GetByUserIdAsync(42))
            .ReturnsAsync(cart);
        harness.AddressRepository
            .Setup(repository => repository.GetByIdAsync(10))
            .ReturnsAsync(new Address
            {
                Id = 10,
                UserId = 42,
                AddressLine1 = "10 Test Street",
                City = "Bhopal",
                PostalCode = "462001",
                Country = "India"
            });
        harness.VariantRepository
            .Setup(repository => repository.GetByIdAsync(55))
            .ReturnsAsync(new ProductVariant
            {
                Id = 55,
                IsActive = true,
                StockQuantity = 10,
                Price = 100m,
                Strength = "500 mg",
                PackSize = "10 tablets",
                Product = new Product { Id = 5, Name = "Test Product", IsActive = true }
            });

        Order? persistedOrder = null;
        harness.OrderRepository
            .Setup(repository => repository.AddAsync(It.IsAny<Order>()))
            .Callback<Order>(order =>
            {
                order.Id = 123;
                persistedOrder = order;
            })
            .Returns(Task.CompletedTask);
        harness.OrderRepository
            .Setup(repository => repository.GetByUserIdAndIdempotencyKeyAsync(42, "checkout-attempt-2"))
            .ReturnsAsync((Order?)null);
        harness.OrderRepository
            .Setup(repository => repository.AddStatusHistoryAsync(It.IsAny<OrderStatusHistory>()))
            .Returns(Task.CompletedTask);
        harness.CartRepository
            .Setup(repository => repository.RemoveSubmittedItemsAsync(
                7,
                It.IsAny<IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)>>()))
            .ReturnsAsync(1);

        var result = await harness.Service.CreateAsync(
            42,
            new CreateOrderDto { AddressId = 10 },
            "checkout-attempt-2");

        Assert.Equal(123, result.Id);
        Assert.Equal(200m, result.TotalAmount);
        Assert.NotNull(persistedOrder);
        Assert.Equal("checkout-attempt-2", persistedOrder.IdempotencyKey);
        Assert.Equal("Pending", persistedOrder.Status);
        Assert.Null(persistedOrder.EnquiryId);
        Assert.Equal(1, result.Items.Count);
        harness.OrderRepository.Verify(repository => repository.AddStatusHistoryAsync(
            It.Is<OrderStatusHistory>(history =>
                history.OrderId == 123 &&
                history.Status == "Pending" &&
                history.Comment == "Direct purchase order created.")), Times.Once);
        harness.CartRepository.Verify(repository => repository.RemoveSubmittedItemsAsync(
            7,
            It.Is<IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)>>(items =>
                items.Count == 1 &&
                items.Single().CartItemId == 77 &&
                items.Single().ProductVariantId == 55 &&
                items.Single().Quantity == 2)), Times.Once);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Once);
        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WhenVariantIsUnavailable_RollsBackAndKeepsCart()
    {
        var harness = CreateHarness();
        harness.CartRepository
            .Setup(repository => repository.GetByUserIdAsync(42))
            .ReturnsAsync(new Cart
            {
                Id = 7,
                UserId = 42,
                Items = [new CartItem { Id = 77, CartId = 7, ProductVariantId = 55, Quantity = 2 }]
            });
        harness.AddressRepository
            .Setup(repository => repository.GetByIdAsync(10))
            .ReturnsAsync(new Address { Id = 10, UserId = 42 });
        harness.VariantRepository
            .Setup(repository => repository.GetByIdAsync(55))
            .ReturnsAsync((ProductVariant?)null);
        harness.OrderRepository
            .Setup(repository => repository.GetByUserIdAndIdempotencyKeyAsync(42, "checkout-attempt-3"))
            .ReturnsAsync((Order?)null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Service.CreateAsync(
                42,
                new CreateOrderDto { AddressId = 10 },
                "checkout-attempt-3"));

        harness.CartRepository.Verify(repository => repository.RemoveSubmittedItemsAsync(
            It.IsAny<int>(),
            It.IsAny<IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)>>()), Times.Never);
        harness.UnitOfWork.Verify(unit => unit.SaveChangesAsync(), Times.Never);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Never);
        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WhenTotalIsBelowMinimum_RollsBackAndKeepsCart()
    {
        var harness = CreateHarness();
        harness.CartRepository
            .Setup(repository => repository.GetByUserIdAsync(42))
            .ReturnsAsync(new Cart
            {
                Id = 7,
                UserId = 42,
                Items = [new CartItem { Id = 77, CartId = 7, ProductVariantId = 55, Quantity = 1 }]
            });
        harness.AddressRepository
            .Setup(repository => repository.GetByIdAsync(10))
            .ReturnsAsync(new Address { Id = 10, UserId = 42 });
        harness.VariantRepository
            .Setup(repository => repository.GetByIdAsync(55))
            .ReturnsAsync(new ProductVariant
            {
                Id = 55,
                IsActive = true,
                StockQuantity = 10,
                Price = 199m,
                Product = new Product { Id = 5, Name = "Test Product", IsActive = true }
            });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Service.CreateAsync(
                42,
                new CreateOrderDto { AddressId = 10 },
                "checkout-below-minimum"));

        Assert.Contains("Minimum order value is $200 USD.", exception.Message);
        harness.OrderRepository.Verify(repository => repository.AddAsync(It.IsAny<Order>()), Times.Never);
        harness.CartRepository.Verify(repository => repository.RemoveSubmittedItemsAsync(
            It.IsAny<int>(),
            It.IsAny<IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)>>()), Times.Never);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Never);
        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WhenAddressBelongsToAnotherUser_RejectsAndRollsBack()
    {
        var harness = CreateHarness();
        harness.CartRepository
            .Setup(repository => repository.GetByUserIdAsync(42))
            .ReturnsAsync(new Cart
            {
                Id = 7,
                UserId = 42,
                Items = [new CartItem { Id = 77, CartId = 7, ProductVariantId = 55, Quantity = 2 }]
            });
        harness.AddressRepository
            .Setup(repository => repository.GetByIdAsync(10))
            .ReturnsAsync(new Address { Id = 10, UserId = 999 });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Service.CreateAsync(
                42,
                new CreateOrderDto { AddressId = 10 },
                "checkout-foreign-address"));

        harness.VariantRepository.Verify(repository => repository.GetByIdAsync(It.IsAny<int>()), Times.Never);
        harness.OrderRepository.Verify(repository => repository.AddAsync(It.IsAny<Order>()), Times.Never);
        harness.CartRepository.Verify(repository => repository.RemoveSubmittedItemsAsync(
            It.IsAny<int>(),
            It.IsAny<IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)>>()), Times.Never);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Never);
        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Once);
    }

    private static string RequestHash(int addressId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"addressId:{addressId}")));

    private static Harness CreateHarness()
    {
        var transaction = new Mock<ITransaction>();
        transaction.Setup(item => item.CommitAsync()).Returns(Task.CompletedTask);
        transaction.Setup(item => item.RollbackAsync()).Returns(Task.CompletedTask);
        transaction.Setup(item => item.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(item => item.BeginTransactionAsync()).ReturnsAsync(transaction.Object);
        unitOfWork.Setup(item => item.SaveChangesAsync()).ReturnsAsync(1);

        var orderRepository = new Mock<IOrderRepository>();
        orderRepository.Setup(repository => repository.GetByUserIdAndIdempotencyKeyAsync(
                It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((Order?)null);
        orderRepository.Setup(repository => repository.AddAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);
        orderRepository.Setup(repository => repository.AddStatusHistoryAsync(It.IsAny<OrderStatusHistory>()))
            .Returns(Task.CompletedTask);

        var cartRepository = new Mock<ICartRepository>();
        cartRepository.Setup(repository => repository.RemoveSubmittedItemsAsync(
                It.IsAny<int>(),
                It.IsAny<IReadOnlyCollection<(int ProductVariantId, int Quantity)>>()))
            .ReturnsAsync(0);
        cartRepository.Setup(repository => repository.RemoveSubmittedItemsAsync(
                It.IsAny<int>(),
                It.IsAny<IReadOnlyCollection<(int CartItemId, int ProductVariantId, int Quantity)>>()))
            .ReturnsAsync(0);

        var addressRepository = new Mock<IAddressRepository>();
        var variantRepository = new Mock<IProductVariantRepository>();

        return new Harness(
            new OrderService(
                orderRepository.Object,
                cartRepository.Object,
                addressRepository.Object,
                variantRepository.Object,
                new Mock<IEnquiryRepository>().Object,
                new Mock<IQuotationRepository>().Object,
                new Mock<IPaymentRepository>().Object,
                unitOfWork.Object),
            orderRepository,
            cartRepository,
            addressRepository,
            variantRepository,
            unitOfWork,
            transaction);
    }

    private sealed record Harness(
        OrderService Service,
        Mock<IOrderRepository> OrderRepository,
        Mock<ICartRepository> CartRepository,
        Mock<IAddressRepository> AddressRepository,
        Mock<IProductVariantRepository> VariantRepository,
        Mock<IUnitOfWork> UnitOfWork,
        Mock<ITransaction> Transaction);
}
