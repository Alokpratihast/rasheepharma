using System.Text.Json.Serialization;

namespace RashePharma.Application.DTOs.Products;

public class ProductUpdateDto
{
    public string Name { get; set; } = string.Empty;

    public string Slug { get; set; } = string.Empty;

    public string? GenericName { get; set; }

    public string? Composition { get; set; }

    public string? DosageForm { get; set; }

    public string? Description { get; set; }

    private string? _uses;

    public string? Uses
    {
        get => _uses;
        set
        {
            _uses = value;
            UsesSpecified = true;
        }
    }

    [JsonIgnore]
    public bool UsesSpecified { get; private set; }

    public string? BrandName { get; set; }

    public string? Manufacturer { get; set; }

    public int CategoryId { get; set; }

    public bool IsActive { get; set; }

    public bool IsFeatured { get; set; }
}
