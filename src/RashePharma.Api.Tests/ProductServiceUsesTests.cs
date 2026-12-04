using System.Text.Json;
using Moq;
using RashePharma.Application.DTOs.Products;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class ProductServiceUsesTests
{
    private readonly Mock<IProductRepository> _products = new();
    private readonly Mock<ICategoryRepository> _categories = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly ProductService _service;
    private readonly Category _category = new() { Id = 4, Name = "Test category" };

    public ProductServiceUsesTests()
    {
        _service = new ProductService(_products.Object, _categories.Object, _unitOfWork.Object);
        _categories.Setup(repository => repository.GetByIdAsync(_category.Id))
            .ReturnsAsync(_category);
        _unitOfWork.Setup(unitOfWork => unitOfWork.SaveChangesAsync())
            .ReturnsAsync(1);
    }

    [Fact]
    public async Task CreateAsync_WithUses_PersistsAndReturnsUses()
    {
        Product? persisted = null;
        _products.Setup(repository => repository.ExistsBySlugAsync("test-product"))
            .ReturnsAsync(false);
        _products.Setup(repository => repository.AddAsync(It.IsAny<Product>()))
            .Callback<Product>(product =>
            {
                product.Id = 12;
                product.Category = _category;
                persisted = product;
            })
            .Returns(Task.CompletedTask);
        _products.Setup(repository => repository.GetByIdAsync(12))
            .ReturnsAsync(() => persisted);

        var result = await _service.CreateAsync(new ProductCreateDto
        {
            Name = "Test product",
            Slug = "test-product",
            CategoryId = _category.Id,
            Uses = "For testing"
        });

        Assert.Equal("For testing", persisted?.Uses);
        Assert.Equal("For testing", result.Uses);
    }

    [Fact]
    public async Task CreateAsync_WithoutUses_RemainsOptional()
    {
        Product? persisted = null;
        _products.Setup(repository => repository.ExistsBySlugAsync("without-uses"))
            .ReturnsAsync(false);
        _products.Setup(repository => repository.AddAsync(It.IsAny<Product>()))
            .Callback<Product>(product =>
            {
                product.Id = 13;
                product.Category = _category;
                persisted = product;
            })
            .Returns(Task.CompletedTask);
        _products.Setup(repository => repository.GetByIdAsync(13))
            .ReturnsAsync(() => persisted);

        var result = await _service.CreateAsync(new ProductCreateDto
        {
            Name = "Without Uses",
            Slug = "without-uses",
            CategoryId = _category.Id
        });

        Assert.Null(persisted?.Uses);
        Assert.Null(result.Uses);
    }

    [Fact]
    public async Task UpdateAsync_WithChangedUses_UpdatesAndReturnsUses()
    {
        var product = ExistingProduct("Old uses");
        SetupExistingProduct(product);

        var result = await _service.UpdateAsync(product.Id, UpdateDto("New uses"));

        Assert.Equal("New uses", product.Uses);
        Assert.Equal("New uses", result?.Uses);
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsUsesInProductDetails()
    {
        var product = ExistingProduct("Details response uses");
        _products.Setup(repository => repository.GetByIdAsync(product.Id))
            .ReturnsAsync(product);

        var result = await _service.GetByIdAsync(product.Id);

        Assert.Equal("Details response uses", result?.Uses);
    }

    [Fact]
    public async Task GetAllAsync_ReturnsUsesInProductList()
    {
        var product = ExistingProduct("List response uses");
        _products.Setup(repository => repository.GetAllAsync())
            .ReturnsAsync([product]);

        var result = await _service.GetAllAsync();

        Assert.Equal("List response uses", Assert.Single(result).Uses);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task UpdateAsync_WithExplicitNullOrEmptyUses_ClearsValue(string? uses)
    {
        var product = ExistingProduct("Previously set");
        SetupExistingProduct(product);

        var result = await _service.UpdateAsync(product.Id, UpdateDto(uses));

        Assert.Equal(uses, product.Uses);
        Assert.Equal(uses, result?.Uses);
    }

    [Fact]
    public async Task UpdateAsync_WhenUsesIsOmitted_PreservesExistingValue()
    {
        var product = ExistingProduct("Preserve me");
        SetupExistingProduct(product);
        var dto = JsonSerializer.Deserialize<ProductUpdateDto>(
            """{"name":"Updated product","slug":"existing-product","categoryId":4,"isActive":true,"isFeatured":false}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(dto);
        var result = await _service.UpdateAsync(product.Id, dto);

        Assert.Equal("Preserve me", product.Uses);
        Assert.Equal("Preserve me", result?.Uses);
    }

    private Product ExistingProduct(string? uses) => new()
    {
        Id = 21,
        Name = "Existing product",
        Slug = "existing-product",
        CategoryId = _category.Id,
        Category = _category,
        Uses = uses
    };

    private void SetupExistingProduct(Product product)
    {
        _products.Setup(repository => repository.GetByIdAsync(product.Id))
            .ReturnsAsync(product);
        _products.Setup(repository => repository.ExistsBySlugAsync(It.IsAny<string>()))
            .ReturnsAsync(false);
        _products.Setup(repository => repository.UpdateAsync(product))
            .Returns(Task.CompletedTask);
    }

    private ProductUpdateDto UpdateDto(string? uses) => new()
    {
        Name = "Updated product",
        Slug = "existing-product",
        CategoryId = _category.Id,
        IsActive = true,
        IsFeatured = false,
        Uses = uses
    };
}
