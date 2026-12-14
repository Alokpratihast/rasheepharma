using RashePharma.Application.DTOs.Quotations;

using RashePharma.Application.Interfaces;

using RashePharma.Application.Interfaces.Repositories;

using RashePharma.Application.Interfaces.Services;

using RashePharma.Domain.Entities;



namespace RashePharma.Application.Services;



public class QuotationService : IQuotationService

{

    private readonly IQuotationRepository _quotationRepository;

    private readonly IEnquiryRepository _enquiryRepository;

    private readonly IProductVariantRepository _variantRepository;

    private readonly IUnitOfWork _unitOfWork;



    private readonly IEmailNotificationRepository _emailNotificationRepository;

    private readonly IEmailNotificationService _emailNotificationService;



    private static readonly HashSet<string> CustomerDecisionStatuses =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Accepted",
            "Rejected",
            "Expired"
        };

    private static readonly HashSet<string> AllowedCurrencies =

        new(StringComparer.OrdinalIgnoreCase)

        {

            "USD",

            "EUR",

            "GBP",

            "INR"

        };



    public QuotationService(

        IQuotationRepository quotationRepository,

        IEnquiryRepository enquiryRepository,

        IProductVariantRepository variantRepository,

        IEmailNotificationRepository emailNotificationRepository,

        IUnitOfWork unitOfWork,
        IEmailNotificationService emailNotificationService)

    {

        _quotationRepository = quotationRepository;

        _enquiryRepository = enquiryRepository;

        _variantRepository = variantRepository;

               _emailNotificationRepository = emailNotificationRepository;
        _unitOfWork = unitOfWork;
        _emailNotificationService = emailNotificationService;

    }



    public async Task<List<QuotationListDto>> GetAllAsync()

    {

        var quotations =

            await _quotationRepository.GetAllAsync();



        return quotations

            .Select(MapToListDto)

            .ToList();

    }



    public async Task<List<QuotationListDto>> GetByUserIdAsync(

        int userId)

    {

        var quotations =

            await _quotationRepository.GetByUserIdAsync(userId);



        return quotations

            .Select(MapToListDto)

            .ToList();

    }



    public async Task<List<QuotationListDto>> GetByEnquiryIdAsync(

        int enquiryId,

        int userId)

    {

        var quotations =

            await _quotationRepository

                .GetByEnquiryIdAsync(enquiryId);



        return quotations

            .Where(q => q.UserId == userId)

            .Select(MapToListDto)

            .ToList();

    }



    public async Task<List<QuotationListDto>> GetByEnquiryIdForAdminAsync(

        int enquiryId)

    {

        var quotations =

            await _quotationRepository

                .GetByEnquiryIdAsync(enquiryId);



        return quotations

            .Select(MapToListDto)

            .ToList();

    }



    public async Task<QuotationDetailsDto?> GetByIdAsync(

        int id,

        int userId)

    {

        var quotation =

            await _quotationRepository.GetByIdAsync(id);



        if (quotation == null)

            return null;



        if (quotation.UserId != userId)

            return null;



        return MapToDetailsDto(quotation);

    }



    public async Task<QuotationDetailsDto?> GetByIdForAdminAsync(

        int id)

    {

        var quotation =

            await _quotationRepository.GetByIdAsync(id);



        if (quotation == null)

            return null;



        return MapToDetailsDto(quotation);

    }



    public async Task<QuotationDetailsDto?> GetByQuoteNumberAsync(

        string quoteNumber,

        int userId)

    {

        var quotation =

            await _quotationRepository

                .GetByQuoteNumberAsync(quoteNumber);



        if (quotation == null)

            return null;



        if (quotation.UserId != userId)

            return null;



        return MapToDetailsDto(quotation);

    }



    public async Task<QuotationDetailsDto?> GetByQuoteNumberForAdminAsync(

        string quoteNumber)

    {

        var quotation =

            await _quotationRepository

                .GetByQuoteNumberAsync(quoteNumber);



        if (quotation == null)

            return null;



        return MapToDetailsDto(quotation);

    }



    private async Task<List<QuotationItem>> BuildQuotationItemsAsync(Enquiry enquiry, IReadOnlyCollection<CreateQuotationItemDto> items)
    {
        if (items == null || items.Count == 0) throw new InvalidOperationException("Quotation must contain at least one item.");
        var requested = enquiry.Items.ToDictionary(x => x.ProductVariantId, x => x.Quantity);
        var ids = items.Select(x => x.ProductVariantId).ToArray();
        if (ids.Distinct().Count() != ids.Length) throw new InvalidOperationException("A product variant can only appear once in a quotation.");
        if (ids.Length != requested.Count || ids.Any(id => !requested.ContainsKey(id))) throw new InvalidOperationException("Quotation items must match all product variants in the enquiry.");
        var result = new List<QuotationItem>();
        foreach (var item in items)
        {
            if (item.ProductVariantId <= 0) throw new InvalidOperationException("Product variant is required.");
            if (item.Quantity <= 0 || item.Quantity > 1_000_000) throw new InvalidOperationException("Quotation item quantity must be between 1 and 1,000,000.");
            if (!requested.ContainsKey(item.ProductVariantId)) throw new InvalidOperationException("Quotation items must use product variants included in the enquiry.");
            if (item.UnitPrice <= 0 || item.UnitPrice > 1_000_000_000m) throw new InvalidOperationException("Quotation item unit price must be greater than zero and no more than 1,000,000,000.");
            var variant = await _variantRepository.GetByIdAsync(item.ProductVariantId);
            if (variant == null) throw new InvalidOperationException($"Product variant {item.ProductVariantId} not found.");
            if (!variant.IsActive) throw new InvalidOperationException($"Product variant {item.ProductVariantId} is inactive.");
            if (variant.Product == null || !variant.Product.IsActive) throw new InvalidOperationException($"Product for variant {item.ProductVariantId} is inactive.");
            var price = decimal.Round(item.UnitPrice, 2, MidpointRounding.AwayFromZero);
            result.Add(new QuotationItem { ProductVariantId = item.ProductVariantId, ProductVariant = variant, Quantity = item.Quantity, UnitPrice = price, TotalPrice = price * item.Quantity });
        }
        return result;
    }

    private static string ValidateQuotationHeader(string currencyInput, DateTime validUntil, string? notes)
    {
        if (validUntil <= DateTime.UtcNow) throw new InvalidOperationException("Quotation validity date must be in the future.");
        if (string.IsNullOrWhiteSpace(currencyInput)) throw new InvalidOperationException("Currency is required.");
        if (notes?.Length > 2000) throw new InvalidOperationException("Quotation notes cannot exceed 2000 characters.");
        var currency = currencyInput.Trim().ToUpperInvariant();
        if (!AllowedCurrencies.Contains(currency)) throw new InvalidOperationException($"Unsupported currency: {currencyInput}");
        return currency;
    }

    public async Task<QuotationDetailsDto> CreateAsync(CreateQuotationDto dto, int userId)
    {
        if (dto == null) throw new ArgumentNullException(nameof(dto));
        var currency = ValidateQuotationHeader(dto.Currency, dto.ValidUntil, dto.Notes);
        var enquiry = await _enquiryRepository.GetByIdAsync(dto.EnquiryId) ?? throw new InvalidOperationException("Enquiry not found.");
        if (!string.Equals(enquiry.Status, "Approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Approve the enquiry before creating a quotation.");
        if (string.IsNullOrWhiteSpace(enquiry.Email)) throw new InvalidOperationException("Customer email is required to send the quotation.");
        if ((await _quotationRepository.GetByEnquiryIdAsync(dto.EnquiryId)).Count > 0)
            throw new InvalidOperationException("A quotation already exists for this enquiry. Edit the existing quotation instead.");
        var items = await BuildQuotationItemsAsync(enquiry, dto.Items);
        var quotation = new Quotation { EnquiryId = dto.EnquiryId, UserId = enquiry.UserId, QuoteNumber = GenerateQuoteNumber(), Currency = currency, Status = "Draft", ValidUntil = dto.ValidUntil, Notes = dto.Notes?.Trim(), Items = items, TotalAmount = items.Sum(x => x.TotalPrice) };
        var transaction = await _unitOfWork.BeginTransactionAsync();
        try
        {
            await _quotationRepository.AddAsync(quotation);
            await _unitOfWork.SaveChangesAsync();
            await _emailNotificationRepository.AddAsync(new EmailNotification { QuotationId = quotation.Id, Type = "Quotation", Status = "Pending", AttemptCount = 0, CreatedAt = DateTime.UtcNow });
            await _unitOfWork.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch { await transaction.RollbackAsync(); throw; }
        finally { await transaction.DisposeAsync(); }
        await _emailNotificationService.ProcessPendingNotificationsAsync(10);
        var created = await _quotationRepository.GetByIdAsync(quotation.Id) ?? throw new InvalidOperationException("Quotation could not be loaded after creation.");
        return MapToDetailsDto(created);
    }

    public async Task<QuotationDetailsDto?> UpdateAsync(int id, UpdateQuotationDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var quotation = await _quotationRepository.GetByIdAsync(id);
        if (quotation == null)
            return null;

        await ApplyQuotationUpdateAsync(quotation, dto);
        await _quotationRepository.UpdateAsync(quotation);
        await _unitOfWork.SaveChangesAsync();

        var updated = await _quotationRepository.GetByIdAsync(id);
        return updated == null ? null : MapToDetailsDto(updated);
    }

    public async Task<QuotationDetailsDto?> UpdateAndResendAsync(int id, UpdateQuotationDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var quotation = await _quotationRepository.GetByIdAsync(id);
        if (quotation == null)
            return null;

        var notification = await _emailNotificationRepository.GetByQuotationAndTypeAsync(id, "Quotation");
        if (notification == null)
            throw new InvalidOperationException(
                "Quotation email notification was not found. Changes were not saved and resend was not queued.");

        if (string.Equals(notification.Status, "Processing", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(notification.Status, "Pending", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Quotation email is already queued or processing. Wait for the current attempt before resending.");
        }

        await using var transaction = await _unitOfWork.BeginTransactionAsync();
        try
        {
            await ApplyQuotationUpdateAsync(quotation, dto);

            notification.Status = "Pending";
            notification.AttemptCount = 0;
            notification.LastAttemptAt = null;
            notification.SentAt = null;
            notification.ErrorMessage = null;
            notification.CreatedAt = DateTime.UtcNow;

            await _quotationRepository.UpdateAsync(quotation);
            await _emailNotificationRepository.UpdateAsync(notification);
            await _unitOfWork.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        // Email delivery is deliberately outside the database transaction.
        await _emailNotificationService.ProcessPendingNotificationsAsync(10);
        return await GetByIdForAdminAsync(id);
    }

    private async Task ApplyQuotationUpdateAsync(Quotation quotation, UpdateQuotationDto dto)
    {
        var currency = ValidateQuotationHeader(dto.Currency, dto.ValidUntil, dto.Notes);

        if (new[] { "Accepted", "Rejected", "Expired" }
            .Contains(quotation.Status, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A quotation in its current status cannot be edited.");
        }

        // Load the enquiry explicitly with its Items collection. The QuotationRepository
        // includes the Enquiry navigation, but does not include Enquiry.Items.
        var enquiry = await _enquiryRepository.GetByIdAsync(quotation.EnquiryId) ??
            throw new InvalidOperationException("Enquiry not found.");
        if (!string.Equals(enquiry.Status, "Approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only an approved enquiry can have its quotation edited.");

        var replacements = await BuildQuotationItemsAsync(enquiry, dto.Items);
        foreach (var current in quotation.Items)
        {
            var replacement = replacements.Single(x => x.ProductVariantId == current.ProductVariantId);
            current.Quantity = replacement.Quantity;
            current.UnitPrice = replacement.UnitPrice;
            current.TotalPrice = replacement.TotalPrice;
        }

        quotation.Currency = currency;
        quotation.ValidUntil = dto.ValidUntil;
        quotation.Notes = dto.Notes?.Trim();
        quotation.TotalAmount = quotation.Items.Sum(x => x.TotalPrice);
        quotation.UpdatedAt = DateTime.UtcNow;
    }

    public async Task<bool> UpdateStatusAsync(int id, UpdateQuotationStatusDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        if (string.IsNullOrWhiteSpace(dto.Status))
            throw new InvalidOperationException("Quotation status is required.");

        var status = dto.Status.Trim();
        if (!CustomerDecisionStatuses.Contains(status))
        {
            throw new InvalidOperationException(
                $"Invalid quotation status: {dto.Status}. Only Accepted, Rejected, or Expired can be set manually.");
        }

        var quotation = await _quotationRepository.GetByIdAsync(id);
        if (quotation == null)
            return false;

        if (!string.Equals(quotation.Status, "Sent", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Quotation status can only be changed after the quotation has been sent. Current status: {quotation.Status}.");
        }

        quotation.Status = status;
        quotation.UpdatedAt = DateTime.UtcNow;
        await _quotationRepository.UpdateAsync(quotation);
        await _unitOfWork.SaveChangesAsync();

        return true;
    }

    private static string GenerateQuoteNumber()

    {

        return $"QUO-{DateTime.UtcNow:yyyyMMddHHmmssfff}";

    }



    private static QuotationListDto MapToListDto(

        Quotation quotation)

    {

        return new QuotationListDto

        {

            Id = quotation.Id,

            QuoteNumber = quotation.QuoteNumber,

            EnquiryId = quotation.EnquiryId,

            TotalAmount = quotation.TotalAmount,

            Currency = quotation.Currency,

            Status = quotation.Status,

            ValidUntil = quotation.ValidUntil,

            CreatedAt = quotation.CreatedAt

        };

    }



    private static QuotationDetailsDto MapToDetailsDto(

        Quotation quotation)

    {

        return new QuotationDetailsDto

        {

            Id = quotation.Id,

            QuoteNumber = quotation.QuoteNumber,

            EnquiryId = quotation.EnquiryId,

            TotalAmount = quotation.TotalAmount,

            Currency = quotation.Currency,

            Status = quotation.Status,

            ValidUntil = quotation.ValidUntil,

            Notes = quotation.Notes,

            CreatedAt = quotation.CreatedAt,

            UpdatedAt = quotation.UpdatedAt,



            Items = quotation.Items

                .Select(item => new QuotationItemDto

                {

                    Id = item.Id,

                    ProductVariantId = item.ProductVariantId,

                    ProductName = item.ProductVariant.Product.Name,

                    Strength = item.ProductVariant.Strength,

                    PackSize = item.ProductVariant.PackSize,

                    Quantity = item.Quantity,

                    UnitPrice = item.UnitPrice,

                    TotalPrice = item.TotalPrice

                })

                .ToList()

        };

    }

}
