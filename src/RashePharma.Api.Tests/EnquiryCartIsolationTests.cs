using Moq;
using RashePharma.Application.DTOs.Enquiries;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class EnquiryCartIsolationTests
{
    [Fact]
    public async Task CreateAsync_RemovesOnlyLinesSubmittedInThisEnquiry()
    {
        var harness = CreateHarness();
        var dto = CreateDto((101, 2), (202, 5));

        var result = await harness.Service.CreateAsync(dto, 42);

        Assert.Equal(1, result.Id);
        harness.CartRepository.Verify(
    repository => repository.RemoveSubmittedItemsAsync(
        7,
        It.Is<IReadOnlyCollection<(int ProductVariantId, int Quantity)>>(items =>
            items.Count == 2 &&
            items.Any(item =>
                item.ProductVariantId == 101 &&
                item.Quantity == 2) &&
            items.Any(item =>
                item.ProductVariantId == 202 &&
                item.Quantity == 5))),
    Times.Once);
        harness.CartRepository.Verify(
            repository => repository.ClearItemsAsync(It.IsAny<int>()),
            Times.Never);
        harness.UnitOfWork.Verify(unit => unit.SaveChangesAsync(), Times.AtLeast(2));
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Once);
        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WhenVariantValidationFails_DoesNotRemoveCartItemsAndRollsBack()
    {
        var harness = CreateHarness();
        harness.VariantRepository
            .Setup(repository => repository.GetByIdAsync(202))
            .ReturnsAsync((ProductVariant?)null);

        var dto = CreateDto((101, 2), (202, 5));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Service.CreateAsync(dto, 42));

        harness.CartRepository.Verify(
            repository => repository.RemoveSubmittedItemsAsync(
                It.IsAny<int>(),
                It.IsAny<IReadOnlyCollection<(int ProductVariantId, int Quantity)>>()),
            Times.Never);
        harness.UnitOfWork.Verify(unit => unit.SaveChangesAsync(), Times.Never);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Never);
        harness.Transaction.Verify(transaction => transaction.RollbackAsync(), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WhenCartNoLongerExists_StillPersistsIndependentEnquiry()
    {
        var harness = CreateHarness();
        harness.CartRepository
            .Setup(repository => repository.GetByUserIdAsync(42))
            .ReturnsAsync((Cart?)null);

        var result = await harness.Service.CreateAsync(CreateDto((303, 1)), 42);

        Assert.Equal(1, result.Id);
        harness.CartRepository.Verify(
            repository => repository.RemoveSubmittedItemsAsync(
                It.IsAny<int>(),
                It.IsAny<IReadOnlyCollection<(int ProductVariantId, int Quantity)>>()),
            Times.Never);
        harness.Transaction.Verify(transaction => transaction.CommitAsync(), Times.Once);
    }

    private static Harness CreateHarness()
    {
        var transaction = new Mock<ITransaction>();
        transaction.Setup(x => x.CommitAsync()).Returns(Task.CompletedTask);
        transaction.Setup(x => x.RollbackAsync()).Returns(Task.CompletedTask);
        transaction.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.BeginTransactionAsync())
            .ReturnsAsync(transaction.Object);
        unitOfWork.Setup(x => x.SaveChangesAsync()).ReturnsAsync(1);

        var enquiryRepository = new Mock<IEnquiryRepository>();
        Enquiry? createdEnquiry = null;
        enquiryRepository.Setup(x => x.AddAsync(It.IsAny<Enquiry>()))
            .Callback<Enquiry>(enquiry =>
            {
                enquiry.Id = 1;
                foreach (var item in enquiry.Items)
                {
                    item.ProductVariant = new ProductVariant
                    {
                        Id = item.ProductVariantId,
                        IsActive = true,
                        Product = new Product
                        {
                            Id = item.ProductVariantId,
                            Name = $"Product {item.ProductVariantId}",
                            IsActive = true
                        }
                    };
                }
                createdEnquiry = enquiry;
            })
            .Returns(Task.CompletedTask);
        enquiryRepository.Setup(x => x.GetByIdAsync(1))
            .ReturnsAsync(() => createdEnquiry);

        var variantRepository = new Mock<IProductVariantRepository>();
        variantRepository.Setup(x => x.GetByIdAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => new ProductVariant
            {
                Id = id,
                IsActive = true,
                Product = new Product { Id = id, Name = $"Product {id}", IsActive = true }
            });

        var addressRepository = new Mock<IAddressRepository>();
        addressRepository.Setup(x => x.GetByIdAsync(10))
            .ReturnsAsync(new Address
            {
                Id = 10,
                UserId = 42,
                AddressLine1 = "10 Test Street",
                City = "Bhopal",
                PostalCode = "462001",
                Country = "India"
            });

        var cartRepository = new Mock<ICartRepository>();
        cartRepository.Setup(x => x.GetByUserIdAsync(42))
            .ReturnsAsync(new Cart { Id = 7, UserId = 42 });
        cartRepository.Setup(x => x.RemoveSubmittedItemsAsync(
                It.IsAny<int>(),
                It.IsAny<IReadOnlyCollection<(int ProductVariantId, int Quantity)>>()))
            .ReturnsAsync(1);

        var emailRepository = new Mock<IEmailNotificationRepository>();
        emailRepository.Setup(x => x.AddAsync(It.IsAny<EmailNotification>()))
            .Returns(Task.CompletedTask);

        var emailService = new Mock<IEmailNotificationService>();
        emailService.Setup(x => x.ProcessPendingNotificationsAsync(10))
            .ReturnsAsync(0);

        var service = new EnquiryService(
            enquiryRepository.Object,
            variantRepository.Object,
            addressRepository.Object,
            cartRepository.Object,
            emailRepository.Object,
            unitOfWork.Object,
            emailService.Object);

        return new Harness(
            service,
            cartRepository,
            variantRepository,
            unitOfWork,
            transaction);
    }

    private static CreateEnquiryDto CreateDto(params (int VariantId, int Quantity)[] items) =>
        new()
        {
            AddressId = 10,
            CustomerName = "Test Customer",
            Email = "customer@example.test",
            Country = "India",
            BusinessType = "B2B",
            Items = items.Select(item => new CreateEnquiryItemDto
            {
                ProductVariantId = item.VariantId,
                Quantity = item.Quantity
            }).ToList()
        };

    private sealed record Harness(
        EnquiryService Service,
        Mock<ICartRepository> CartRepository,
        Mock<IProductVariantRepository> VariantRepository,
        Mock<IUnitOfWork> UnitOfWork,
        Mock<ITransaction> Transaction);
}