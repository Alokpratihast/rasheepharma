using Moq;
using RashePharma.Application.DTOs.Quotations;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class QuotationWorkflowTests
{
    [Fact]
    public async Task UpdateStatus_RejectsManualSentTransition()
    {
        var quotationRepository = new Mock<IQuotationRepository>();
        quotationRepository
            .Setup(x => x.GetByIdAsync(17))
            .ReturnsAsync(new Quotation { Id = 17, Status = "Draft" });

        var service = CreateService(quotationRepository.Object);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateStatusAsync(17, new UpdateQuotationStatusDto { Status = "Sent" }));

        Assert.Contains("Only Accepted, Rejected, or Expired", exception.Message);
        quotationRepository.Verify(x => x.UpdateAsync(It.IsAny<Quotation>()), Times.Never);
    }

    [Theory]
    [InlineData("Accepted")]
    [InlineData("Rejected")]
    [InlineData("Expired")]
    public async Task UpdateStatus_AllowsCustomerDecisionOnlyAfterEmailWasSent(string status)
    {
        var quotation = new Quotation { Id = 17, Status = "Sent" };
        var quotationRepository = new Mock<IQuotationRepository>();
        quotationRepository
            .Setup(x => x.GetByIdAsync(17))
            .ReturnsAsync(quotation);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync()).ReturnsAsync(1);

        var service = CreateService(quotationRepository.Object, unitOfWork.Object);

        var updated = await service.UpdateStatusAsync(
            17,
            new UpdateQuotationStatusDto { Status = status });

        Assert.True(updated);
        Assert.Equal(status, quotation.Status);
        quotationRepository.Verify(x => x.UpdateAsync(quotation), Times.Once);
        unitOfWork.Verify(x => x.SaveChangesAsync(), Times.Once);
    }

    [Fact]
    public async Task UpdateStatus_RejectsCustomerDecisionWhileQuotationIsDraft()
    {
        var quotationRepository = new Mock<IQuotationRepository>();
        quotationRepository
            .Setup(x => x.GetByIdAsync(17))
            .ReturnsAsync(new Quotation { Id = 17, Status = "Draft" });

        var service = CreateService(quotationRepository.Object);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateStatusAsync(17, new UpdateQuotationStatusDto { Status = "Accepted" }));

        Assert.Contains("only be changed after the quotation has been sent", exception.Message);
        quotationRepository.Verify(x => x.UpdateAsync(It.IsAny<Quotation>()), Times.Never);
    }

    [Fact]
    public async Task UpdateStatus_ReturnsFalseWhenQuotationDoesNotExist()
    {
        var quotationRepository = new Mock<IQuotationRepository>();
        quotationRepository
            .Setup(x => x.GetByIdAsync(17))
            .ReturnsAsync((Quotation?)null);

        var service = CreateService(quotationRepository.Object);

        var updated = await service.UpdateStatusAsync(
            17,
            new UpdateQuotationStatusDto { Status = "Accepted" });

        Assert.False(updated);
    }

    private static QuotationService CreateService(
        IQuotationRepository quotationRepository,
        IUnitOfWork? unitOfWork = null)
    {
        return new QuotationService(
            quotationRepository,
            Mock.Of<IEnquiryRepository>(),
            Mock.Of<IProductVariantRepository>(),
            Mock.Of<IEmailNotificationRepository>(),
            unitOfWork ?? Mock.Of<IUnitOfWork>(),
            Mock.Of<IEmailNotificationService>());
    }
}
