using Moq;
using RashePharma.Application.DTOs.Quotations;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class QuotationServiceEditTests
{
    private readonly Mock<IQuotationRepository> _quotations = new();
    private readonly Mock<IEnquiryRepository> _enquiries = new();
    private readonly Mock<IProductVariantRepository> _variants = new();
    private readonly Mock<IEmailNotificationRepository> _notifications = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IEmailNotificationService> _email = new();
    private readonly QuotationService _service;

    public QuotationServiceEditTests()
{
    _service = new QuotationService(
        _quotations.Object,
        _enquiries.Object,
        _variants.Object,
        _notifications.Object,
        _unitOfWork.Object,
        _email.Object);

    _unitOfWork.Setup(x => x.SaveChangesAsync()).ReturnsAsync(1);

    _quotations
        .Setup(x => x.UpdateAsync(It.IsAny<Quotation>()))
        .Returns(Task.CompletedTask);

    // Mock database transaction
    var transaction = new Mock<ITransaction>();

    transaction
        .Setup(x => x.CommitAsync())
        .Returns(Task.CompletedTask);

    transaction
        .Setup(x => x.RollbackAsync())
        .Returns(Task.CompletedTask);

    transaction
        .Setup(x => x.DisposeAsync())
        .Returns(ValueTask.CompletedTask);

    _unitOfWork
        .Setup(x => x.BeginTransactionAsync())
        .ReturnsAsync(transaction.Object);
}

    [Fact]
    public async Task CreateAsync_WhenEnquiryIsNotApproved_RejectsBeforeCreatingQuotation()
    {
        var enquiry = EnquiryFixture();
        enquiry.Status = "Pending";
        _enquiries.Setup(x => x.GetByIdAsync(enquiry.Id)).ReturnsAsync(enquiry);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.CreateAsync(CreateDto(), 7));

        Assert.Contains("Approve the enquiry", exception.Message);
        _quotations.Verify(x => x.AddAsync(It.IsAny<Quotation>()), Times.Never);
        _email.Verify(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WhenQuotationAlreadyExists_RejectsDuplicateAndDoesNotSend()
    {
        var enquiry = EnquiryFixture();
        _enquiries.Setup(x => x.GetByIdAsync(enquiry.Id)).ReturnsAsync(enquiry);
        _quotations.Setup(x => x.GetByEnquiryIdAsync(enquiry.Id))
            .ReturnsAsync(new List<Quotation> { QuotationFixture(enquiry) });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.CreateAsync(CreateDto(), 7));

        Assert.Contains("already exists", exception.Message);
        _email.Verify(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_LoadsEnquiryItems_WhenQuotationEnquiryNavigationIsIncomplete()
    {
        // Reproduce the repository shape: Quotation.Enquiry is included, but Enquiry.Items is not.
        var incompleteEnquiry = EnquiryFixture();
        incompleteEnquiry.Items = new List<EnquiryItem>();

        var quotation = QuotationFixture(incompleteEnquiry);
        var completeEnquiry = EnquiryFixture();

        _quotations.Setup(x => x.GetByIdAsync(quotation.Id)).ReturnsAsync(quotation);
        _enquiries.Setup(x => x.GetByIdAsync(quotation.EnquiryId)).ReturnsAsync(completeEnquiry);
        _variants.Setup(x => x.GetByIdAsync(31)).ReturnsAsync(VariantFixture());

        var result = await _service.UpdateAsync(quotation.Id, UpdateDto(22m));

        Assert.NotNull(result);
        Assert.Equal(quotation.Id, result.Id);
        Assert.Equal("QUO-KEEP-ME", result.QuoteNumber);
        Assert.Equal(901, Assert.Single(quotation.Items).Id);
        Assert.Equal(22m, Assert.Single(quotation.Items).UnitPrice);
        _enquiries.Verify(x => x.GetByIdAsync(quotation.EnquiryId), Times.Once);
        _email.Verify(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_AllowsAdminToAdjustRequestedQuantity()
    {
        var enquiry = EnquiryFixture();
        var quotation = QuotationFixture(enquiry);
        _quotations.Setup(x => x.GetByIdAsync(quotation.Id)).ReturnsAsync(quotation);
        _enquiries.Setup(x => x.GetByIdAsync(quotation.EnquiryId)).ReturnsAsync(enquiry);
        _variants.Setup(x => x.GetByIdAsync(31)).ReturnsAsync(VariantFixture());

        var dto = UpdateDto(12.50m);
        dto.Items.Single().Quantity = 5;

        var result = await _service.UpdateAsync(quotation.Id, dto);

        Assert.NotNull(result);
        var item = Assert.Single(quotation.Items);
        Assert.Equal(5, item.Quantity);
        Assert.Equal(12.50m, item.UnitPrice);
        Assert.Equal(62.50m, item.TotalPrice);
        Assert.Equal(62.50m, quotation.TotalAmount);
    }

    [Fact]
    public async Task UpdateAsync_WithInvalidPrice_RejectsWithoutSaving()
    {
        var quotation = QuotationFixture(EnquiryFixture());
        _quotations.Setup(x => x.GetByIdAsync(quotation.Id)).ReturnsAsync(quotation);
        _enquiries.Setup(x => x.GetByIdAsync(quotation.EnquiryId)).ReturnsAsync(quotation.Enquiry!);
        _variants.Setup(x => x.GetByIdAsync(31)).ReturnsAsync(VariantFixture());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.UpdateAsync(quotation.Id, UpdateDto(0m)));

        Assert.Contains("unit price", exception.Message);
        _unitOfWork.Verify(x => x.SaveChangesAsync(), Times.Never);
    }

    [Fact]
    public async Task UpdateAndResendAsync_WhenNotificationIsSent_RequeuesSameNotification()
    {
        var quotation = QuotationFixture(EnquiryFixture());
        var notification = new EmailNotification
        {
            Id = 777, QuotationId = quotation.Id, Type = "Quotation",
            Status = "Sent", AttemptCount = 2, SentAt = DateTime.UtcNow
        };
        _quotations.Setup(x => x.GetByIdAsync(quotation.Id)).ReturnsAsync(quotation);
        _enquiries.Setup(x => x.GetByIdAsync(quotation.EnquiryId)).ReturnsAsync(quotation.Enquiry!);
        _variants.Setup(x => x.GetByIdAsync(31)).ReturnsAsync(VariantFixture());
        _notifications.Setup(x => x.GetByQuotationAndTypeAsync(quotation.Id, "Quotation"))
            .ReturnsAsync(notification);

        var result = await _service.UpdateAndResendAsync(quotation.Id, UpdateDto(23m));

        Assert.NotNull(result);
        Assert.Equal(quotation.Id, result.Id);
        Assert.Equal(777, notification.Id);
        Assert.Equal("Pending", notification.Status);
        Assert.Equal(0, notification.AttemptCount);
        _email.Verify(x => x.ProcessPendingNotificationsAsync(10), Times.Once);
    }

    [Fact]
    public async Task UpdateAndResendAsync_WhenNotificationIsProcessing_RejectsResend()
    {
        var quotation = QuotationFixture(EnquiryFixture());
        var notification = new EmailNotification
        {
            Id = 778, QuotationId = quotation.Id, Type = "Quotation",
            Status = "Processing", AttemptCount = 1
        };
        _quotations.Setup(x => x.GetByIdAsync(quotation.Id)).ReturnsAsync(quotation);
        _enquiries.Setup(x => x.GetByIdAsync(quotation.EnquiryId)).ReturnsAsync(quotation.Enquiry!);
        _variants.Setup(x => x.GetByIdAsync(31)).ReturnsAsync(VariantFixture());
        _notifications.Setup(x => x.GetByQuotationAndTypeAsync(quotation.Id, "Quotation"))
            .ReturnsAsync(notification);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.UpdateAndResendAsync(quotation.Id, UpdateDto(24m)));

        Assert.Equal("Processing", notification.Status);
        _email.Verify(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()), Times.Never);
    }

    private static Enquiry EnquiryFixture() => new()
    {
        Id = 15,
        Email = "customer@example.test",
        Status = "Approved",
        UserId = 7,
        Items = new List<EnquiryItem>
        {
            new() { ProductVariantId = 31, Quantity = 2, ProductVariant = VariantFixture() }
        }
    };

    private static ProductVariant VariantFixture() => new()
    {
        Id = 31,
        IsActive = true,
        Product = new Product { Id = 8, Name = "Test product", IsActive = true }
    };

    private static Quotation QuotationFixture(Enquiry enquiry) => new()
    {
        Id = 81,
        EnquiryId = enquiry.Id,
        Enquiry = enquiry,
        QuoteNumber = "QUO-KEEP-ME",
        Currency = "USD",
        Status = "Sent",
        ValidUntil = DateTime.UtcNow.AddDays(10),
        Items = new List<QuotationItem>
        {
            new() { Id = 901, ProductVariantId = 31, ProductVariant = VariantFixture(), Quantity = 2, UnitPrice = 10m, TotalPrice = 20m }
        }
    };

    private static CreateQuotationDto CreateDto() => new()
    {
        EnquiryId = 15,
        Currency = "USD",
        ValidUntil = DateTime.UtcNow.AddDays(5),
        Items = new List<CreateQuotationItemDto>
        {
            new() { ProductVariantId = 31, Quantity = 2, UnitPrice = 10m }
        }
    };

    private static UpdateQuotationDto UpdateDto(decimal price) => new()
    {
        Currency = "USD",
        ValidUntil = DateTime.UtcNow.AddDays(20),
        Notes = "Updated",
        Items = new List<CreateQuotationItemDto>
        {
            new() { ProductVariantId = 31, Quantity = 2, UnitPrice = price }
        }
    };
}
