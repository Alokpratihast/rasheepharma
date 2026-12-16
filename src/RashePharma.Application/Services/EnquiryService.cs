using RashePharma.Application.DTOs.Enquiries;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Application.Services;

public class EnquiryService : IEnquiryService
{
    private const int MaxEnquiryItems = 20;
    private readonly IEnquiryRepository _enquiryRepository;
    private readonly IProductVariantRepository _variantRepository;
    private readonly IAddressRepository _addressRepository;
    private readonly ICartRepository _cartRepository;
    private readonly IEmailNotificationRepository _emailNotificationRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IEmailNotificationService _emailNotificationService;

    private const string EnquiryEmailNotificationType = "Enquiry";

    public EnquiryService(
        IEnquiryRepository enquiryRepository,
        IProductVariantRepository variantRepository,
        IAddressRepository addressRepository,
        ICartRepository cartRepository,
        IEmailNotificationRepository emailNotificationRepository,
        IUnitOfWork unitOfWork,
        IEmailNotificationService emailNotificationService)
    {
        _enquiryRepository = enquiryRepository;
        _variantRepository = variantRepository;
        _addressRepository = addressRepository;
        _cartRepository = cartRepository;
        _emailNotificationRepository = emailNotificationRepository;
        _unitOfWork = unitOfWork;
        _emailNotificationService = emailNotificationService;
    }

    public async Task<List<EnquiryListDto>> GetAllAsync()
    {
        var enquiries = await _enquiryRepository.GetAllAsync();
        return enquiries.Select(MapToListDto).ToList();
    }

    public async Task<List<EnquiryListDto>> GetByUserIdAsync(int userId)
    {
        var enquiries = await _enquiryRepository.GetByUserIdAsync(userId);
        return enquiries.Select(MapToListDto).ToList();
    }

    public async Task<EnquiryDetailsDto?> GetByIdAsync(int id, int userId)
    {
        var enquiry = await _enquiryRepository.GetByIdAsync(id);
        if (enquiry == null || enquiry.UserId != userId)
            return null;

        return MapToDetailsDto(enquiry);
    }

    public async Task<EnquiryDetailsDto?> GetByIdForAdminAsync(int id)
    {
        var enquiry = await _enquiryRepository.GetByIdAsync(id);
        return enquiry == null ? null : MapToDetailsDto(enquiry);
    }

    public async Task<EnquiryDetailsDto?> GetByEnquiryNumberAsync(
        string enquiryNumber, int userId)
    {
        var enquiry = await _enquiryRepository.GetByEnquiryNumberAsync(enquiryNumber);
        if (enquiry == null || enquiry.UserId != userId)
            return null;

        return MapToDetailsDto(enquiry);
    }

    public async Task<EnquiryDetailsDto?> GetByEnquiryNumberForAdminAsync(
        string enquiryNumber)
    {
        var enquiry = await _enquiryRepository.GetByEnquiryNumberAsync(enquiryNumber);
        return enquiry == null ? null : MapToDetailsDto(enquiry);
    }

    public async Task<EnquiryDetailsDto> CreateAsync(CreateEnquiryDto dto, int? userId)
    {
        ArgumentNullException.ThrowIfNull(dto);

        if (dto.Items == null)
            throw new InvalidOperationException("Enquiry items cannot be null.");

        if (dto.Items.Count == 0)
            throw new InvalidOperationException(
                "An enquiry must contain at least one product item.");

        if (dto.Items.Count > MaxEnquiryItems)
            throw new InvalidOperationException(
                $"An enquiry cannot contain more than {MaxEnquiryItems} items.");

        var duplicateVariantIds = dto.Items
            .GroupBy(item => item.ProductVariantId)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();

        if (duplicateVariantIds.Length > 0)
            throw new InvalidOperationException(
                "The same product variant cannot be added more than once to an enquiry.");

        if (userId == null)
            throw new InvalidOperationException("A signed-in customer is required to submit a checkout enquiry.");

        if (dto.AddressId <= 0)
            throw new InvalidOperationException("A delivery address is required to submit an enquiry.");

        var address = await _addressRepository.GetByIdAsync(dto.AddressId);
        if (address == null || address.UserId != userId.Value)
            throw new InvalidOperationException("Invalid delivery address.");

        if (string.IsNullOrWhiteSpace(address.AddressLine1) ||
            string.IsNullOrWhiteSpace(address.City) ||
            string.IsNullOrWhiteSpace(address.PostalCode) ||
            string.IsNullOrWhiteSpace(address.Country))
            throw new InvalidOperationException("The delivery address must include address, city, postal code and country.");

        await using var transaction = await _unitOfWork.BeginTransactionAsync();
        var enquiry = new Enquiry();

        try
        {
            enquiry = new Enquiry
            {
                UserId = userId,
                EnquiryNumber = GenerateEnquiryNumber(),
                CustomerName = dto.CustomerName,
                Email = dto.Email,
                PhoneNumber = dto.PhoneNumber,
                Country = dto.Country,
                BusinessType = dto.BusinessType,
                Message = dto.Message,
                Status = "Pending",
                ShippingAddressLine1 = address?.AddressLine1,
                ShippingAddressLine2 = address?.AddressLine2,
                ShippingCity = address?.City,
                ShippingState = address?.State,
                ShippingPostalCode = address?.PostalCode,
                ShippingCountry = address?.Country
            };

            foreach (var item in dto.Items)
            {
                if (item.ProductVariantId <= 0)
                    throw new InvalidOperationException("A valid product variant is required.");

                if (item.Quantity <= 0)
                    throw new InvalidOperationException(
                        "Enquiry item quantity must be greater than zero.");

                var variant = await _variantRepository.GetByIdAsync(item.ProductVariantId);
                if (variant == null)
                    throw new InvalidOperationException(
                        $"Product variant with id {item.ProductVariantId} was not found.");

                if (!variant.IsActive)
                    throw new InvalidOperationException(
                        $"Product variant with id {item.ProductVariantId} is inactive.");

                if (variant.Product == null)
                    throw new InvalidOperationException(
                        $"Product for variant {item.ProductVariantId} could not be loaded.");

                if (!variant.Product.IsActive)
                    throw new InvalidOperationException(
                        $"Product for variant {item.ProductVariantId} is inactive.");

                enquiry.Items.Add(new EnquiryItem
                {
                    ProductVariantId = item.ProductVariantId,
                    Quantity = item.Quantity,
                    Message = item.Message
                });
            }

            await _enquiryRepository.AddAsync(enquiry);

            var emailNotification = new EmailNotification
            {
                Enquiry = enquiry,
                Type = EnquiryEmailNotificationType,
                Status = "Pending",
                AttemptCount = 0,
                CreatedAt = DateTime.UtcNow
            };

            await _emailNotificationRepository.AddAsync(emailNotification);

            var customerAcknowledgement = new EmailNotification
            {
                Enquiry = enquiry,
                Type = "EnquiryAcknowledgement",
                Status = "Pending",
                AttemptCount = 0,
                CreatedAt = DateTime.UtcNow
            };

            await _emailNotificationRepository.AddAsync(customerAcknowledgement);
            await _unitOfWork.SaveChangesAsync();

            // Remove only the cart lines represented by this enquiry. The
            // repository also matches the submitted quantity, so a line
            // changed concurrently after checkout loaded it is preserved.
            var cart = await _cartRepository.GetByUserIdAsync(userId.Value);
            if (cart != null)
            {
                var submittedCartItems = dto.Items
                    .Select(item => (item.ProductVariantId, item.Quantity))
                    .ToArray();

                await _cartRepository.RemoveSubmittedItemsAsync(
                    cart.Id,
                    submittedCartItems);

                await _unitOfWork.SaveChangesAsync();
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        await _emailNotificationService.ProcessPendingNotificationsAsync(10);

        var createdEnquiry = await _enquiryRepository.GetByIdAsync(enquiry.Id);
        if (createdEnquiry == null)
            throw new InvalidOperationException(
                "Enquiry could not be loaded after creation.");

        return MapToDetailsDto(createdEnquiry);
    }

    public async Task<bool> UpdateStatusAsync(int id, UpdateEnquiryStatusDto dto)
    {
        var enquiry = await _enquiryRepository.GetByIdAsync(id);
        if (enquiry == null)
            return false;

        if (string.IsNullOrWhiteSpace(dto.Status))
            throw new InvalidOperationException("Enquiry status is required.");

        var allowedStatuses = new[]
        {
            "Pending", "Contacted", "Approved", "Quoted", "Closed", "Rejected"
        };
        var requestedStatus = allowedStatuses.FirstOrDefault(
            status => string.Equals(status, dto.Status.Trim(), StringComparison.OrdinalIgnoreCase));

        if (requestedStatus == null)
            throw new InvalidOperationException($"Invalid enquiry status '{dto.Status}'.");

        var allowedTransitions = enquiry.Status.ToLowerInvariant() switch
        {
            "pending" => new[] { "Contacted", "Approved", "Rejected", "Closed" },
            "contacted" => new[] { "Approved", "Rejected", "Closed" },
            "quoted" => new[] { "Approved", "Rejected", "Closed" },
            "approved" => new[] { "Approved" },
            "rejected" => new[] { "Rejected" },
            "closed" => new[] { "Closed" },
            _ => Array.Empty<string>()
        };

        if (!allowedTransitions.Contains(requestedStatus, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Enquiry status cannot transition from '{enquiry.Status}' to '{requestedStatus}'.");

        enquiry.Status = requestedStatus;
        enquiry.UpdatedAt = DateTime.UtcNow;
        await _enquiryRepository.UpdateAsync(enquiry);
        await _unitOfWork.SaveChangesAsync();
        return true;
    }

    private static string GenerateEnquiryNumber() =>
        $"ENQ-{DateTime.UtcNow:yyyyMMddHHmmssfff}";

    private static EnquiryListDto MapToListDto(Enquiry enquiry) =>
        new()
        {
            Id = enquiry.Id,
            EnquiryNumber = enquiry.EnquiryNumber,
            CustomerName = enquiry.CustomerName,
            Email = enquiry.Email,
            Country = enquiry.Country,
            BusinessType = enquiry.BusinessType,
            Status = enquiry.Status,
            CreatedAt = enquiry.CreatedAt,
            Items = enquiry.Items.Select(item => new EnquiryItemDto
            {
                Id = item.Id,
                ProductVariantId = item.ProductVariantId,
                ProductName = item.ProductVariant.Product.Name,
                Strength = item.ProductVariant.Strength,
                PackSize = item.ProductVariant.PackSize,
                Quantity = item.Quantity,
                Message = item.Message
            }).ToList()
        };

    private static EnquiryDetailsDto MapToDetailsDto(Enquiry enquiry) =>
        new()
        {
            Id = enquiry.Id,
            EnquiryNumber = enquiry.EnquiryNumber,
            CustomerName = enquiry.CustomerName,
            Email = enquiry.Email,
            PhoneNumber = enquiry.PhoneNumber,
            Country = enquiry.Country,
            BusinessType = enquiry.BusinessType,
            Message = enquiry.Message,
            Status = enquiry.Status,
            ShippingAddressLine1 = enquiry.ShippingAddressLine1,
            ShippingAddressLine2 = enquiry.ShippingAddressLine2,
            ShippingCity = enquiry.ShippingCity,
            ShippingState = enquiry.ShippingState,
            ShippingPostalCode = enquiry.ShippingPostalCode,
            ShippingCountry = enquiry.ShippingCountry,
            CreatedAt = enquiry.CreatedAt,
            Items = enquiry.Items.Select(item => new EnquiryItemDto
            {
                Id = item.Id,
                ProductVariantId = item.ProductVariantId,
                ProductName = item.ProductVariant.Product.Name,
                Strength = item.ProductVariant.Strength,
                PackSize = item.ProductVariant.PackSize,
                Quantity = item.Quantity,
                Message = item.Message
            }).ToList()
        };
}