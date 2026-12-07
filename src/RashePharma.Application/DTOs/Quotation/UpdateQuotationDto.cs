namespace RashePharma.Application.DTOs.Quotations;

public class UpdateQuotationDto
{
    public string Currency { get; set; } = "USD";
    public DateTime ValidUntil { get; set; }
    public string? Notes { get; set; }
    public List<CreateQuotationItemDto> Items { get; set; } = new();
}
