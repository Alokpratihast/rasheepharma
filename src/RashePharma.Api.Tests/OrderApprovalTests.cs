using Microsoft.EntityFrameworkCore;
using Moq;
using RashePharma.Application.DTOs.Orders;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class OrderApprovalTests
{
    [Fact]
    public async Task ApproveEnquiryAsync_CreatesOrderFromApprovedQuotationValues()
    {
        var enquiry = EnquiryFixture();
        var quotation = QuotationFixture(enquiry, "USD");
        Order? createdOrder = null;
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id)).ReturnsAsync((Order?)null);
        orders.Setup(x => x.AddAsync(It.IsAny<Order>()))
            .Callback<Order>(order =>
            {
                createdOrder = order;
                order.Id = 301;
                order.User = new User { Id = 7, FirstName = "Test", LastName = "Buyer", Email = "buyer@example.test" };
                foreach (var item in order.Items)
                    item.ProductVariant = quotation.Items.Single(q => q.ProductVariantId == item.ProductVariantId).ProductVariant;
            })
            .Returns(Task.CompletedTask);
        orders.Setup(x => x.GetByIdForAdminAsync(301)).Returns(() => Task.FromResult(createdOrder));

        var enquiries = new Mock<IEnquiryRepository>();
        enquiries.Setup(x => x.GetByIdAsync(enquiry.Id)).ReturnsAsync(enquiry);
        enquiries.Setup(x => x.UpdateAsync(It.IsAny<Enquiry>())).Returns(Task.CompletedTask);

        var quotations = new Mock<IQuotationRepository>();
        quotations.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id)).ReturnsAsync(new List<Quotation> { quotation });
        quotations.Setup(x => x.UpdateAsync(It.IsAny<Quotation>())).Returns(Task.CompletedTask);

        var variants = new Mock<IProductVariantRepository>();
        variants.Setup(x => x.GetByIdAsync(31)).ReturnsAsync(quotation.Items.Single().ProductVariant);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync()).ReturnsAsync(1);
        var transaction = new Mock<ITransaction>();
        transaction.Setup(x => x.CommitAsync()).Returns(Task.CompletedTask);
        transaction.Setup(x => x.RollbackAsync()).Returns(Task.CompletedTask);
        transaction.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
        unitOfWork.Setup(x => x.BeginTransactionAsync()).ReturnsAsync(transaction.Object);

        var service = new OrderService(
            orders.Object,
            Mock.Of<ICartRepository>(),
            Mock.Of<IAddressRepository>(),
            variants.Object,
            enquiries.Object,
            quotations.Object,
            Mock.Of<IPaymentRepository>(),
            unitOfWork.Object);

        var result = await service.ApproveEnquiryAsync(enquiry.Id);

        Assert.NotNull(result);
        Assert.Equal(301, result.Id);
        Assert.Equal(200m, result.TotalAmount);
        Assert.Equal("Approved", result.Status);
        Assert.Equal("Approved", createdOrder?.Status);
        Assert.Equal(10, Assert.Single(result.Items).Quantity);
        Assert.Equal(20m, Assert.Single(result.Items).UnitPrice);
        Assert.Equal("Approved", enquiry.Status);
        Assert.Equal("Accepted", quotation.Status);
        Assert.NotNull(createdOrder?.ApprovedAtUtc);
        transaction.Verify(x => x.CommitAsync(), Times.Once);
    }

    [Fact]
    public async Task ApproveEnquiryAsync_RequiresFirstStageApprovalBeforeOrderCreation()
    {
        var enquiry = EnquiryFixture();
        enquiry.Status = "Pending";
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id)).ReturnsAsync((Order?)null);
        var enquiries = new Mock<IEnquiryRepository>();
        enquiries.Setup(x => x.GetByIdAsync(enquiry.Id)).ReturnsAsync(enquiry);

        var service = CreateService(orders, enquiries, new Mock<IQuotationRepository>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ApproveEnquiryAsync(enquiry.Id));

        Assert.Contains("Approve the enquiry before", exception.Message);
        orders.Verify(x => x.AddAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task ApproveEnquiryAsync_RejectsNonUsdQuotationBeforeCreatingOrder()
    {
        var enquiry = EnquiryFixture();
        var quotation = QuotationFixture(enquiry, "INR");
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id)).ReturnsAsync((Order?)null);
        var enquiries = new Mock<IEnquiryRepository>();
        enquiries.Setup(x => x.GetByIdAsync(enquiry.Id)).ReturnsAsync(enquiry);
        var quotations = new Mock<IQuotationRepository>();
        quotations.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id)).ReturnsAsync(new List<Quotation> { quotation });

        var service = CreateService(orders, enquiries, quotations);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ApproveEnquiryAsync(enquiry.Id));

        Assert.Contains("USD only", exception.Message);
        orders.Verify(x => x.AddAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task ApproveEnquiryAsync_ReturnsExistingOrderWithoutCreatingDuplicate()
    {
        var existing = new Order
        {
            Id = 92,
            UserId = 7,
            EnquiryId = 15,
            ApprovedAtUtc = DateTime.UtcNow,
            OrderNumber = "ORD-EXISTING",
            Currency = "USD",
            TotalAmount = 200m,
            Status = "Approved",
            ShippingAddressLine1 = "12 Main Road",
            ShippingCity = "Bengaluru",
            ShippingPostalCode = "560001",
            ShippingCountry = "India",
            Items = new List<OrderItem>
            {
                new()
                {
                    ProductVariantId = 31,
                    ProductName = "Test product",
                    Quantity = 10,
                    UnitPrice = 20m
                }
            }
        };
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByEnquiryIdAsync(15)).ReturnsAsync(existing);

        var service = CreateService(orders, new Mock<IEnquiryRepository>(), new Mock<IQuotationRepository>());

        var result = await service.ApproveEnquiryAsync(15);

        Assert.NotNull(result);
        Assert.Equal("ORD-EXISTING", result.OrderNumber);
        orders.Verify(x => x.AddAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task UpdateStatusAsync_RejectsManualPaidStatus()
    {
        var order = new Order { Id = 44, Status = "Pending" };
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(order.Id)).ReturnsAsync(order);

        var service = CreateService(
            orders,
            new Mock<IEnquiryRepository>(),
            new Mock<IQuotationRepository>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateStatusAsync(order.Id, new UpdateOrderStatusDto { Status = "Paid" }));

        Assert.Contains("verified payment provider flow", exception.Message);
        orders.Verify(x => x.UpdateAsync(It.IsAny<Order>()), Times.Never);
        orders.Verify(x => x.AddStatusHistoryAsync(It.IsAny<OrderStatusHistory>()), Times.Never);
    }

    [Fact]
    public async Task UpdateStatusAsync_DoesNotAllowAdminToManuallySetApproved()
    {
        var order = new Order { Id = 48, Status = "Pending", EnquiryId = 15 };
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(order.Id)).ReturnsAsync(order);

        var service = CreateService(
            orders,
            new Mock<IEnquiryRepository>(),
            new Mock<IQuotationRepository>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateStatusAsync(order.Id, new UpdateOrderStatusDto { Status = "Approved" }));

        Assert.Contains("cannot transition", exception.Message);
        orders.Verify(x => x.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task UpdateStatusAsync_NormalizesLegacyApprovedB2bOrder()
    {
        var order = new Order
        {
            Id = 49,
            Status = "Pending",
            EnquiryId = 15,
            ApprovedAtUtc = DateTime.UtcNow
        };
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(order.Id)).ReturnsAsync(order);
        orders.Setup(x => x.UpdateAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);
        orders.Setup(x => x.AddStatusHistoryAsync(It.IsAny<OrderStatusHistory>())).Returns(Task.CompletedTask);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync()).ReturnsAsync(1);
        var service = new OrderService(
            orders.Object,
            Mock.Of<ICartRepository>(),
            Mock.Of<IAddressRepository>(),
            Mock.Of<IProductVariantRepository>(),
            Mock.Of<IEnquiryRepository>(),
            Mock.Of<IQuotationRepository>(),
            Mock.Of<IPaymentRepository>(),
            unitOfWork.Object);

        var updated = await service.UpdateStatusAsync(
            order.Id,
            new UpdateOrderStatusDto { Status = "Approved" });

        Assert.True(updated);
        Assert.Equal("Approved", order.Status);
        orders.Verify(x => x.AddStatusHistoryAsync(
            It.Is<OrderStatusHistory>(history => history.Status == "Approved")), Times.Once);
    }

    [Fact]
    public async Task UpdateStatusAsync_DoesNotAllowFulfilmentBeforePayment()
    {
        var order = new Order { Id = 46, Status = "Pending", EnquiryId = 15 };
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(order.Id)).ReturnsAsync(order);

        var service = CreateService(
            orders,
            new Mock<IEnquiryRepository>(),
            new Mock<IQuotationRepository>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateStatusAsync(order.Id, new UpdateOrderStatusDto { Status = "Processing" }));

        Assert.Contains("cannot transition", exception.Message);
        orders.Verify(x => x.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task UpdateStatusAsync_RejectsCancellationWhileCheckoutIsActive()
    {
        var order = new Order { Id = 47, Status = "Approved", EnquiryId = 15 };
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(order.Id)).ReturnsAsync(order);

        var payments = new Mock<IPaymentRepository>();
        payments.Setup(x => x.GetActiveCheckoutByOrderIdAsync(order.Id))
            .ReturnsAsync(new Payment { Id = 71, OrderId = order.Id, Status = "Pending" });

        var service = new OrderService(
            orders.Object,
            Mock.Of<ICartRepository>(),
            Mock.Of<IAddressRepository>(),
            Mock.Of<IProductVariantRepository>(),
            Mock.Of<IEnquiryRepository>(),
            Mock.Of<IQuotationRepository>(),
            payments.Object,
            Mock.Of<IUnitOfWork>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateStatusAsync(order.Id, new UpdateOrderStatusDto { Status = "Cancelled" }));

        Assert.Contains("payment attempt is active", exception.Message);
        orders.Verify(x => x.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task UpdateStatusAsync_RejectsInvalidStatusTransition()
    {
        var order = new Order { Id = 45, Status = "Pending" };
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByIdAsync(order.Id)).ReturnsAsync(order);

        var service = CreateService(
            orders,
            new Mock<IEnquiryRepository>(),
            new Mock<IQuotationRepository>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateStatusAsync(order.Id, new UpdateOrderStatusDto { Status = "Delivered" }));

        Assert.Contains("cannot transition", exception.Message);
        orders.Verify(x => x.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task ApproveEnquiryAsync_WhenAnotherRequestWinsUniqueIndexRace_ReturnsExistingOrder()
    {
        var enquiry = EnquiryFixture();
        var quotation = QuotationFixture(enquiry, "USD");
        var committedOrder = new Order
        {
            Id = 302,
            UserId = 7,
            EnquiryId = enquiry.Id,
            ApprovedAtUtc = DateTime.UtcNow,
            OrderNumber = "ORD-CONCURRENT",
            TotalAmount = 200m,
            Currency = "USD",
            Status = "Approved",
            Items = new List<OrderItem>
            {
                new() { ProductVariantId = 31, ProductName = "Test product", Quantity = 10, UnitPrice = 20m }
            }
        };

        var lookupCount = 0;
        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id))
            .Returns(() => Task.FromResult<Order?>(++lookupCount == 1 ? null : committedOrder));
        orders.Setup(x => x.AddAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);

        var enquiries = new Mock<IEnquiryRepository>();
        enquiries.Setup(x => x.GetByIdAsync(enquiry.Id)).ReturnsAsync(enquiry);
        var quotations = new Mock<IQuotationRepository>();
        quotations.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id))
            .ReturnsAsync(new List<Quotation> { quotation });
        var variants = new Mock<IProductVariantRepository>();
        variants.Setup(x => x.GetByIdAsync(31)).ReturnsAsync(quotation.Items.Single().ProductVariant);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync())
            .ThrowsAsync(new DbUpdateException("Unique enquiry order index violation.", new Exception()));
        var transaction = new Mock<ITransaction>();
        transaction.Setup(x => x.RollbackAsync()).Returns(Task.CompletedTask);
        transaction.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
        unitOfWork.Setup(x => x.BeginTransactionAsync()).ReturnsAsync(transaction.Object);

        var service = new OrderService(
            orders.Object,
            Mock.Of<ICartRepository>(),
            Mock.Of<IAddressRepository>(),
            variants.Object,
            enquiries.Object,
            quotations.Object,
            Mock.Of<IPaymentRepository>(),
            unitOfWork.Object);

        var result = await service.ApproveEnquiryAsync(enquiry.Id);

        Assert.NotNull(result);
        Assert.Equal("ORD-CONCURRENT", result.OrderNumber);
        transaction.Verify(x => x.RollbackAsync(), Times.Once);
        orders.Verify(x => x.AddAsync(It.IsAny<Order>()), Times.Once);
    }

    private static OrderService CreateService(
        Mock<IOrderRepository> orders,
        Mock<IEnquiryRepository> enquiries,
        Mock<IQuotationRepository> quotations)
    {
        return new OrderService(
            orders.Object,
            Mock.Of<ICartRepository>(),
            Mock.Of<IAddressRepository>(),
            Mock.Of<IProductVariantRepository>(),
            enquiries.Object,
            quotations.Object,
            Mock.Of<IPaymentRepository>(),
            Mock.Of<IUnitOfWork>());
    }

    private static Enquiry EnquiryFixture() => new()
    {
        Id = 15,
        UserId = 7,
        EnquiryNumber = "ENQ-15",
        Status = "Approved",
        ShippingAddressLine1 = "12 Main Road",
        ShippingCity = "Bengaluru",
        ShippingPostalCode = "560001",
        ShippingCountry = "India"
    };

    private static Quotation QuotationFixture(Enquiry enquiry, string currency) => new()
    {
        Id = 81,
        EnquiryId = enquiry.Id,
        UserId = enquiry.UserId,
        QuoteNumber = "QUO-81",
        Currency = currency,
        Status = "Sent",
        ValidUntil = DateTime.UtcNow.AddDays(5),
        TotalAmount = 200m,
        Items = new List<QuotationItem>
        {
            new()
            {
                ProductVariantId = 31,
                Quantity = 10,
                UnitPrice = 20m,
                TotalPrice = 200m,
                ProductVariant = new ProductVariant
                {
                    Id = 31,
                    IsActive = true,
                    StockQuantity = 100,
                    Product = new Product { Id = 8, Name = "Test product", IsActive = true }
                }
            }
        }
    };
}
