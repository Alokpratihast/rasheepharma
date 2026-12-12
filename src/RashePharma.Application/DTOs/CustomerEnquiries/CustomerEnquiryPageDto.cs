namespace RashePharma.Application.DTOs.CustomerEnquiries;

public sealed class CustomerEnquiryPageDto
{
    public IReadOnlyList<CustomerEnquiryListItemDto> Items { get; init; } = [];
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalCount { get; init; }
}

public sealed class CustomerEnquiryListItemDto
{
    public int Id { get; init; }
    public string EnquiryNumber { get; init; } = string.Empty;
    public string EnquiryStatus { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
    public CustomerQuotationSummaryDto? Quotation { get; init; }
    public CustomerOrderSummaryDto? Order { get; init; }
}

public sealed class CustomerQuotationSummaryDto
{
    public int Id { get; init; }
    public string QuoteNumber { get; init; } = string.Empty;
    public decimal TotalAmount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTime ValidUntil { get; init; }
}

public sealed class CustomerOrderSummaryDto
{
    public int Id { get; init; }
    public string OrderNumber { get; init; } = string.Empty;
    public decimal TotalAmount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public string OrderStatus { get; init; } = string.Empty;
    public string PaymentStatus { get; init; } = "Unpaid";
}