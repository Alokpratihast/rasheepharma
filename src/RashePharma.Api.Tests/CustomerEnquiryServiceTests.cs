using Moq;
using RashePharma.Application.DTOs.CustomerEnquiries;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Services;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class CustomerEnquiryServiceTests
{
    [Fact]
    public async Task GetMyEnquiriesAsync_NormalizesPageAndCapsPageSize()
    {
        var expected = new CustomerEnquiryPageDto
        {
            Page = 1,
            PageSize = 50,
            TotalCount = 0
        };

        var repository = new Mock<ICustomerEnquiryReadRepository>();
        repository
            .Setup(x => x.GetPageAsync(42, 1, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var service = new CustomerEnquiryService(repository.Object);

        var result = await service.GetMyEnquiriesAsync(42, 0, 500);

        Assert.Same(expected, result);
        repository.Verify(
            x => x.GetPageAsync(42, 1, 50, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetMyEnquiriesAsync_UsesDefaultPageSizeWhenNotProvided()
    {
        var expected = new CustomerEnquiryPageDto
        {
            Page = 2,
            PageSize = 10,
            TotalCount = 0
        };

        var repository = new Mock<ICustomerEnquiryReadRepository>();
        repository
            .Setup(x => x.GetPageAsync(42, 2, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var service = new CustomerEnquiryService(repository.Object);

        var result = await service.GetMyEnquiriesAsync(42, 2, 0);

        Assert.Same(expected, result);
    }

    [Fact]
    public async Task GetMyEnquiriesAsync_RejectsInvalidUserId()
    {
        var service = new CustomerEnquiryService(
            Mock.Of<ICustomerEnquiryReadRepository>());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => service.GetMyEnquiriesAsync(0, 1, 10));
    }

    [Fact]
    public async Task GetMyEnquiryAsync_RejectsInvalidIdentifiersWithoutQueryingRepository()
    {
        var repository = new Mock<ICustomerEnquiryReadRepository>();
        var service = new CustomerEnquiryService(repository.Object);

        var result = await service.GetMyEnquiryAsync(42, 0);

        Assert.Null(result);
        repository.Verify(
            x => x.GetByIdAsync(
                It.IsAny<int>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
}