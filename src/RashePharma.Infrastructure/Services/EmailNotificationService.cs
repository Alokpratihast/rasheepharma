using System.Globalization;
using System.IO;
using System.Net;

using Microsoft.Extensions.Logging;

using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;
using Microsoft.Extensions.Configuration;
namespace RashePharma.Infrastructure.Services;

public class EmailNotificationService : IEmailNotificationService
{
    private const int MaxAttempts = 5;

    private const string OrderInvoiceType = "OrderInvoice";
    private const string QuotationType = "Quotation";
    private const string EnquiryType = "Enquiry";
    private const string EnquiryAcknowledgementType = "EnquiryAcknowledgement";

    private readonly IEmailNotificationRepository _notificationRepository;
    private readonly IOrderRepository _orderRepository;
    private readonly IUserRepository _userRepository;
    private readonly IQuotationRepository _quotationRepository;
    private readonly IEnquiryRepository _enquiryRepository;
    private readonly IInvoiceService _invoiceService;
    private readonly IEmailService _emailService;
    private readonly IBrochureStorageService _brochureStorageService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<EmailNotificationService> _logger;

    private readonly IConfiguration _configuration;

    public EmailNotificationService(
        IEmailNotificationRepository notificationRepository,
        IOrderRepository orderRepository,
        IUserRepository userRepository,
        IQuotationRepository quotationRepository,
        IEnquiryRepository enquiryRepository,
        IInvoiceService invoiceService,
        IEmailService emailService,
        IBrochureStorageService brochureStorageService,
        IUnitOfWork unitOfWork,
        ILogger<EmailNotificationService> logger,
IConfiguration configuration)
    {
        _notificationRepository = notificationRepository;
        _orderRepository = orderRepository;
        _userRepository = userRepository;
        _quotationRepository = quotationRepository;
        _enquiryRepository = enquiryRepository;
        _invoiceService = invoiceService;
        _emailService = emailService;
        _brochureStorageService = brochureStorageService;
        _unitOfWork = unitOfWork;
        _logger = logger;
        _configuration = configuration;
    }

    public async Task<int> ProcessPendingNotificationsAsync(
        int batchSize)
    {
        if (batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(batchSize),
                "Batch size must be greater than zero.");
        }

        List<EmailNotification> notifications;

        try
        {
            notifications = await _notificationRepository.ClaimPendingAsync(batchSize);
        }
        catch (Exception exception)
        {
            // Email delivery must never undo an already-persisted enquiry,
            // quotation, or payment operation. Pending notifications remain durable.
            _logger.LogError(exception, "Failed to claim pending email notifications.");
            return 0;
        }

        if (notifications.Count == 0)
        {
            return 0;
        }

        _logger.LogInformation(
            "Claimed {NotificationCount} email notifications for processing.",
            notifications.Count);

        foreach (var notification in notifications)
        {
            try
            {
                await ProcessNotificationAsync(notification);
            }
            catch (Exception exception)
            {
                // Notification delivery must not fail the business operation
                // that already committed the enquiry, quotation, or payment.
                _logger.LogError(
                    exception,
                    "Unexpected error while processing email notification {NotificationId}.",
                    notification.Id);
            }
        }

        return notifications.Count;
    }

    private async Task ProcessNotificationAsync(
        EmailNotification notification)
    {
        try
        {
            if (notification.AttemptCount > MaxAttempts)
            {
                _logger.LogWarning(
                    "Skipping email notification {NotificationId} because maximum attempts were exceeded. Type: {Type}, OrderId: {OrderId}, QuotationId: {QuotationId}, EnquiryId: {EnquiryId}",
                    notification.Id,
                    notification.Type,
                    notification.OrderId,
                    notification.QuotationId,
                    notification.EnquiryId);

                return;
            }

            if (string.Equals(
                    notification.Type,
                    OrderInvoiceType,
                    StringComparison.OrdinalIgnoreCase))
            {
                await ProcessOrderInvoiceAsync(notification);
                return;
            }

            if (string.Equals(
                    notification.Type,
                    QuotationType,
                    StringComparison.OrdinalIgnoreCase))
            {
                await ProcessQuotationAsync(notification);
                return;
            }

            if (string.Equals(
                    notification.Type,
                    EnquiryType,
                    StringComparison.OrdinalIgnoreCase))
            {
                await ProcessEnquiryAsync(notification);
                return;
            }

            if (string.Equals(
                    notification.Type,
                    EnquiryAcknowledgementType,
                    StringComparison.OrdinalIgnoreCase))
            {
                await ProcessEnquiryAcknowledgementAsync(notification);
                return;
            }

            throw new InvalidOperationException(
                $"Unsupported email notification type: {notification.Type}");
        }
        catch (Exception ex)
        {
            notification.Status = "Failed";
            notification.ErrorMessage = ex.Message;

            await _notificationRepository
                .UpdateAsync(notification);

            await _unitOfWork.SaveChangesAsync();

            _logger.LogError(
                ex,
                "Failed to process email notification. NotificationId: {NotificationId}, Type: {Type}, OrderId: {OrderId}, QuotationId: {QuotationId}, EnquiryId: {EnquiryId}, Attempt: {Attempt}",
                notification.Id,
                notification.Type,
                notification.OrderId,
                notification.QuotationId,
                notification.EnquiryId,
                notification.AttemptCount);
        }
    }

    private async Task ProcessOrderInvoiceAsync(
        EmailNotification notification)
    {
        if (!notification.OrderId.HasValue)
        {
            throw new InvalidOperationException(
                $"OrderId is required for notification {notification.Id}.");
        }

        var orderId = notification.OrderId.Value;

        var order =
            await _orderRepository.GetByIdAsync(orderId);

        if (order == null)
        {
            throw new InvalidOperationException(
                $"Order {orderId} was not found.");
        }

        var user =
            await _userRepository.GetByIdAsync(order.UserId);

        if (user == null)
        {
            throw new InvalidOperationException(
                $"Customer for order {order.OrderNumber} was not found.");
        }

        if (string.IsNullOrWhiteSpace(user.Email))
        {
            throw new InvalidOperationException(
                $"Customer email is missing for order {order.OrderNumber}.");
        }

        var invoicePdf =
            await _invoiceService.GenerateInvoiceAsync(order.Id);

        var customerName =
            $"{user.FirstName} {user.LastName}".Trim();

        if (string.IsNullOrWhiteSpace(customerName))
        {
            customerName = "Customer";
        }

        var subject =
            $"Rashe Pharma - Invoice {order.OrderNumber}";

        var htmlBody = InvoiceEmailTemplate.Render(
            order,
            customerName,
            user.Email,
            _configuration["Frontend:BaseUrl"],
            _configuration["Company:Name"] ?? "Rashe Pharma",
            _configuration["Company:Phone"] ?? "+91 91104 56656",
            _configuration["Company:Email"] ?? "hr.rashelifescience@gmail.com",
            _configuration["Company:WebsiteUrl"] ?? "https://rashelifesciences.com",
            _configuration["Company:Address"] ?? "01, B Byraveshwara Nagar, Magadi Road, Sunkadakatte, Bangalore, Karnataka 560091");

        var fileName =
            $"Invoice-{order.OrderNumber}.pdf";

        _logger.LogInformation(
            "Sending invoice email. NotificationId: {NotificationId}, OrderId: {OrderId}, OrderNumber: {OrderNumber}, Attempt: {Attempt}",
            notification.Id,
            order.Id,
            order.OrderNumber,
            notification.AttemptCount);

        await _emailService.SendOrderInvoiceAsync(
            user.Email,
            customerName,
            subject,
            htmlBody,
            invoicePdf,
            fileName);

        notification.Status = "Sent";
        notification.SentAt = DateTime.UtcNow;
        notification.ErrorMessage = null;

        await _notificationRepository
            .UpdateAsync(notification);

        await _unitOfWork.SaveChangesAsync();

        _logger.LogInformation(
            "Invoice email sent successfully. NotificationId: {NotificationId}, OrderId: {OrderId}, OrderNumber: {OrderNumber}",
            notification.Id,
            order.Id,
            order.OrderNumber);
    }

    private async Task ProcessQuotationAsync(
        EmailNotification notification)
    {
        if (!notification.QuotationId.HasValue)
        {
            throw new InvalidOperationException(
                $"QuotationId is required for notification {notification.Id}.");
        }

        var quotationId =
            notification.QuotationId.Value;

        var quotation =
            await _quotationRepository
                .GetByIdAsync(quotationId);

        if (quotation == null)
        {
            throw new InvalidOperationException(
                $"Quotation {quotationId} was not found.");
        }

        if (quotation.Enquiry == null)
        {
            throw new InvalidOperationException(
                $"Enquiry for quotation {quotation.QuoteNumber} was not found.");
        }

        var customerEmail =
            quotation.Enquiry.Email?.Trim();

        if (string.IsNullOrWhiteSpace(customerEmail))
        {
            throw new InvalidOperationException(
                $"Customer email is missing for quotation {quotation.QuoteNumber}.");
        }

        var customerName =
            quotation.Enquiry.CustomerName?.Trim();

        if (string.IsNullOrWhiteSpace(customerName))
        {
            customerName = "Customer";
        }

        var subject =
            $"Rashe Pharma - Quotation {quotation.QuoteNumber}";

        var htmlBody = QuotationEmailTemplate.Render(
            quotation,
            customerName,
            _configuration["Frontend:BaseUrl"],
            _configuration["Company:Name"] ?? "Rashe Pharma",
            _configuration["Company:Phone"] ?? "+91 91104 56656",
            _configuration["Company:Email"] ?? "hr.rashelifescience@gmail.com",
            _configuration["Company:WebsiteUrl"] ?? "https://rashelifesciences.com",
            _configuration["Company:Address"] ?? "01, B Byraveshwara Nagar, Magadi Road, Sunkadakatte, Bangalore, Karnataka 560091");

        _logger.LogInformation(
            "Sending quotation email. NotificationId: {NotificationId}, QuotationId: {QuotationId}, QuoteNumber: {QuoteNumber}, Attempt: {Attempt}",
            notification.Id,
            quotation.Id,
            quotation.QuoteNumber,
            notification.AttemptCount);

        EmailAttachment? brochure = null;

        try
        {
            brochure = await _brochureStorageService.DownloadAsync();
        }
        catch (FileNotFoundException exception)
        {
            _logger.LogWarning(
                exception,
                "Configured quotation brochure was not found. Sending quotation email without attachment. QuotationId: {QuotationId}",
                quotation.Id);
        }

        await _emailService.SendAsync(
            customerEmail,
            customerName,
            subject,
            htmlBody,
            brochure);

        notification.Status = "Sent";
        notification.SentAt = DateTime.UtcNow;
        notification.ErrorMessage = null;

        if (string.Equals(quotation.Status, "Draft", StringComparison.OrdinalIgnoreCase))
        {
            quotation.Status = "Sent";
            quotation.UpdatedAt = DateTime.UtcNow;
            await _quotationRepository.UpdateAsync(quotation);
        }

        if (string.Equals(quotation.Enquiry.Status, "Pending", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(quotation.Enquiry.Status, "Contacted", StringComparison.OrdinalIgnoreCase))
        {
            quotation.Enquiry.Status = "Quoted";
            quotation.Enquiry.UpdatedAt = DateTime.UtcNow;
            await _enquiryRepository.UpdateAsync(quotation.Enquiry);
        }

        await _notificationRepository.UpdateAsync(notification);
        await _unitOfWork.SaveChangesAsync();

        _logger.LogInformation(
            "Quotation email sent successfully. NotificationId: {NotificationId}, QuotationId: {QuotationId}, QuoteNumber: {QuoteNumber}",
            notification.Id,
            quotation.Id,
            quotation.QuoteNumber);
    }

    private async Task ProcessEnquiryAcknowledgementAsync(
        EmailNotification notification)
    {
        if (!notification.EnquiryId.HasValue)
        {
            throw new InvalidOperationException(
                $"EnquiryId is required for notification {notification.Id}.");
        }

        var enquiry = await _enquiryRepository.GetByIdAsync(notification.EnquiryId.Value);
        if (enquiry == null)
        {
            throw new InvalidOperationException(
                $"Enquiry {notification.EnquiryId.Value} was not found.");
        }

        var customerEmail = enquiry.Email?.Trim();
        if (string.IsNullOrWhiteSpace(customerEmail))
        {
            throw new InvalidOperationException(
                $"Customer email is missing for enquiry {enquiry.EnquiryNumber}.");
        }

        var customerName = string.IsNullOrWhiteSpace(enquiry.CustomerName)
            ? "Customer"
            : enquiry.CustomerName.Trim();

        var safeCustomerName = WebUtility.HtmlEncode(customerName);
        var safeEnquiryNumber = WebUtility.HtmlEncode(enquiry.EnquiryNumber);
        var companyName = WebUtility.HtmlEncode(
            _configuration["Company:Name"] ?? "Rashe Pharma");

        var subject = $"We received your enquiry {enquiry.EnquiryNumber}";
        var htmlBody = $"""
            <p>Hello {safeCustomerName},</p>
            <p>Thank you for contacting {companyName}. We have received your enquiry.</p>
            <p><strong>Enquiry reference:</strong> {safeEnquiryNumber}</p>
            <p>Our team will review your requirements and get back to you.</p>
            <p>Regards,<br />{companyName}</p>
            """;

        await _emailService.SendAsync(
            customerEmail,
            customerName,
            subject,
            htmlBody);

        notification.Status = "Sent";
        notification.SentAt = DateTime.UtcNow;
        notification.ErrorMessage = null;

        await _notificationRepository.UpdateAsync(notification);
        await _unitOfWork.SaveChangesAsync();

        _logger.LogInformation(
            "Customer enquiry acknowledgement sent. NotificationId: {NotificationId}, EnquiryId: {EnquiryId}, EnquiryNumber: {EnquiryNumber}",
            notification.Id,
            enquiry.Id,
            enquiry.EnquiryNumber);
    }

    private async Task ProcessEnquiryAsync(
        EmailNotification notification)
    {
        if (!notification.EnquiryId.HasValue)
        {
            throw new InvalidOperationException(
                $"EnquiryId is required for notification {notification.Id}.");
        }

        var enquiryId = notification.EnquiryId.Value;

        var enquiry =
            await _enquiryRepository.GetByIdAsync(enquiryId);

        if (enquiry == null)
        {
            throw new InvalidOperationException(
                $"Enquiry {enquiryId} was not found.");
        }

        var customerEmail =
            enquiry.Email?.Trim();

        if (string.IsNullOrWhiteSpace(customerEmail))
        {
            throw new InvalidOperationException(
                $"Customer email is missing for enquiry {enquiry.EnquiryNumber}.");
        }

        var customerName =
            enquiry.CustomerName?.Trim();

        if (string.IsNullOrWhiteSpace(customerName))
        {
            customerName = "Customer";
        }

        customerName =
            WebUtility.HtmlEncode(customerName);

        var enquiryNumber =
            WebUtility.HtmlEncode(
                enquiry.EnquiryNumber);

        var country =
            WebUtility.HtmlEncode(
                enquiry.Country);

        var businessType =
            WebUtility.HtmlEncode(
                enquiry.BusinessType ?? "-");

        var phoneNumber =
            WebUtility.HtmlEncode(
                enquiry.PhoneNumber ?? "-");

        var message =
            string.IsNullOrWhiteSpace(enquiry.Message)
                ? "-"
                : WebUtility.HtmlEncode(enquiry.Message);

        var itemDetails = string.Join(
            "",
            enquiry.Items.Select(item =>
            {
                var productName =
                    WebUtility.HtmlEncode(
                        item.ProductVariant.Product.Name);

                var strength =
                    WebUtility.HtmlEncode(
                        item.ProductVariant.Strength ?? "-");

                var packSize =
                    WebUtility.HtmlEncode(
                        item.ProductVariant.PackSize ?? "-");

                var quantity =
                    item.Quantity.ToString(
                        "N0",
                        CultureInfo.GetCultureInfo("en-US"));

                var itemMessage =
                    string.IsNullOrWhiteSpace(item.Message)
                        ? "-"
                        : WebUtility.HtmlEncode(item.Message);

                return $"""
                    <div style="margin-bottom: 16px; padding: 16px; border: 1px solid #e5e7eb; border-radius: 8px;">

                        <p style="margin: 0 0 8px 0;">
                            <strong>Product:</strong>
                            {productName}
                        </p>

                        <p style="margin: 0 0 8px 0;">
                            <strong>Strength / Pack:</strong>
                            {strength} - {packSize}
                        </p>

                        <p style="margin: 0 0 8px 0;">
                            <strong>Quantity:</strong>
                            {quantity}
                        </p>

                        <p style="margin: 0;">
                            <strong>Item Message:</strong>
                            {itemMessage}
                        </p>

                    </div>
                    """;
            }));

        if (string.IsNullOrWhiteSpace(itemDetails))
        {
            itemDetails = "<p>No products were selected.</p>";
        }

        var subject =
            $"Rashe Pharma - New Enquiry {enquiry.EnquiryNumber}";

        var htmlBody = $"""
            <p>Hello Rashe Pharma Team,</p>

            <p>
                A new enquiry has been submitted through the website.
            </p>

            <h3>Customer Details</h3>

            <p>
                <strong>Enquiry Number:</strong> {enquiryNumber}<br />
                <strong>Name:</strong> {customerName}<br />
                <strong>Email:</strong> {WebUtility.HtmlEncode(customerEmail)}<br />
                <strong>Phone:</strong> {phoneNumber}<br />
                <strong>Country:</strong> {country}<br />
                <strong>Business Type:</strong> {businessType}
            </p>

            <h3>Enquiry Message</h3>

            <p>
                {message}
            </p>

            <h3>Products</h3>

            {itemDetails}

            <p>
                Please review this enquiry and contact the customer
                as required.
            </p>

            <p>
                Regards,<br />
                Rashe Pharma Website
            </p>
            """;

        /*
         * IMPORTANT:
         * Replace this with the Rashe Pharma team's receiving email
         * from configuration if you already have one.
         */
        var recipientEmail =
    _configuration["Email:EnquiryRecipient"];

if (string.IsNullOrWhiteSpace(recipientEmail))
{
    throw new InvalidOperationException(
        "Enquiry recipient email is not configured.");
}

var recipientName = "Rashe Pharma Team";

        _logger.LogInformation(
            "Sending enquiry email. NotificationId: {NotificationId}, EnquiryId: {EnquiryId}, EnquiryNumber: {EnquiryNumber}, Attempt: {Attempt}",
            notification.Id,
            enquiry.Id,
            enquiry.EnquiryNumber,
            notification.AttemptCount);

        await _emailService.SendAsync(
            recipientEmail,
            recipientName,
            subject,
            htmlBody);

        notification.Status = "Sent";
        notification.SentAt = DateTime.UtcNow;
        notification.ErrorMessage = null;

        await _notificationRepository
            .UpdateAsync(notification);

        await _unitOfWork.SaveChangesAsync();

        _logger.LogInformation(
            "Enquiry email sent successfully. NotificationId: {NotificationId}, EnquiryId: {EnquiryId}, EnquiryNumber: {EnquiryNumber}",
            notification.Id,
            enquiry.Id,
            enquiry.EnquiryNumber);
    }
}
