using RashePharma.Application.DTOs.Categories;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Application.Services;

public class CategoryService : ICategoryService
{
    private readonly ICategoryRepository _categoryRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICategoryImageStorageService? _imageStorage;

    public CategoryService(
        ICategoryRepository categoryRepository,
        IUnitOfWork unitOfWork,
        ICategoryImageStorageService? imageStorage = null)
    {
        _categoryRepository = categoryRepository;
        _unitOfWork = unitOfWork;
        _imageStorage = imageStorage;
    }

    public async Task<List<CategoryListDto>> GetAllAsync()
    {
        var categories = await _categoryRepository.GetAllAsync();

        return categories.Select(c => new CategoryListDto
        {
            Id = c.Id,
            Name = c.Name,
            Slug = c.Slug,
            IsActive = c.IsActive,
            Description = c.Description,
            ParentCategoryId = c.ParentCategoryId,
            ParentCategoryName = c.ParentCategory?.Name,
            ImageUrl = string.IsNullOrWhiteSpace(c.ImageStorageKey) ? null : $"/api/Categories/{c.Id}/image"

        }).ToList();
    }

    public async Task<List<CategoryNavigationDto>> GetNavigationAsync()
    {
        var categories = await _categoryRepository.GetNavigationAsync();

        var rootCategories = categories
            .Where(c => c.ParentCategoryId == null && c.IsActive)
            .ToList();

        return rootCategories
            .Select(MapToNavigationDto)
            .ToList();
    }

    public async Task<CategoryDetailsDto?> GetByIdAsync(int id)
    {
        var category = await _categoryRepository.GetByIdAsync(id);

        if (category == null)
            return null;

        return MapToDetailsDto(category);
    }

    public async Task<CategoryDetailsDto?> GetBySlugAsync(string slug)
    {
        var category = await _categoryRepository.GetBySlugAsync(slug);

        if (category == null)
            return null;

        return MapToDetailsDto(category);
    }

    public async Task<CategoryDetailsDto> CreateAsync(CategoryCreateDto dto)
    {
        var slug = CategorySlug.Create(
            string.IsNullOrWhiteSpace(dto.Slug) ? dto.Name : dto.Slug);

        if (string.IsNullOrWhiteSpace(slug))
            throw new InvalidOperationException("Category name must contain URL-safe characters.");

        if (await _categoryRepository.ExistsBySlugAsync(slug))
            throw new InvalidOperationException(
                "A category with this slug already exists.");

        // Validate Parent Category
        if (dto.ParentCategoryId.HasValue)
        {
            var parentCategory =
                await _categoryRepository.GetByIdAsync(dto.ParentCategoryId.Value);

            if (parentCategory == null)
                throw new InvalidOperationException(
                    "The selected parent category does not exist.");
        }

        var category = new Category
        {
            Name = dto.Name.Trim(),
            Slug = slug,
            Description = dto.Description,
            IsActive = dto.IsActive,

            ParentCategoryId = dto.ParentCategoryId
        };

        await _categoryRepository.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();

        return MapToDetailsDto(category);
    }

    public async Task<CategoryDetailsDto?> UpdateAsync(
        int id,
        CategoryUpdateDto dto)
    {
        var category = await _categoryRepository.GetByIdAsync(id);

        if (category == null)
            return null;

        var slug = CategorySlug.Create(
            string.IsNullOrWhiteSpace(dto.Slug) ? dto.Name : dto.Slug);

        if (string.IsNullOrWhiteSpace(slug))
            throw new InvalidOperationException("Category name must contain URL-safe characters.");

        if (category.Slug != slug &&
            await _categoryRepository.ExistsBySlugAsync(slug))
        {
            throw new InvalidOperationException(
                "A category with this slug already exists.");
        }

        // Validate Parent Category
        if (dto.ParentCategoryId.HasValue)
        {
            // Category cannot be its own parent
            if (dto.ParentCategoryId.Value == id)
                throw new InvalidOperationException(
                    "A category cannot be its own parent.");

            var parentCategory =
                await _categoryRepository.GetByIdAsync(dto.ParentCategoryId.Value);

            if (parentCategory == null)
                throw new InvalidOperationException(
                    "The selected parent category does not exist.");
        }

        category.Name = dto.Name.Trim();
        category.Slug = slug;
        category.Description = dto.Description;
        category.IsActive = dto.IsActive;

        category.ParentCategoryId = dto.ParentCategoryId;

        category.UpdatedAt = DateTime.UtcNow;

        await _categoryRepository.UpdateAsync(category);
        await _unitOfWork.SaveChangesAsync();

        return MapToDetailsDto(category);
    }

    public async Task<bool> DeleteAsync(int id)
{
    var category = await _categoryRepository.GetByIdAsync(id);

    if (category == null)
        return false;

    if (await _categoryRepository.HasChildrenAsync(id))
        throw new InvalidOperationException(
            "Cannot delete a category that has child categories.");

    if (await _categoryRepository.HasProductsAsync(id))
        throw new InvalidOperationException(
            "Cannot delete a category that has products.");

    await _categoryRepository.DeleteAsync(category);
    await _unitOfWork.SaveChangesAsync();

    return true;
}


    public async Task<CategoryDetailsDto?> UploadImageAsync(int id, Stream stream, string fileName, string? contentType)
    {
        var category = await _categoryRepository.GetByIdAsync(id);
        if (category == null) return null;
        if (_imageStorage == null) throw new InvalidOperationException("Category image storage is not configured.");
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png"))
            throw new ArgumentException("Only JPG, JPEG and PNG images are supported.");
        if (!stream.CanSeek || stream.Length <= 0 || stream.Length > 5 * 1024 * 1024)
            throw new ArgumentException("Image size must be between 1 byte and 5 MB.");
        var position = stream.Position;
        var header = new byte[8];
        var count = await stream.ReadAsync(header.AsMemory());
        stream.Position = position;
        var jpeg = count >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        var png = count == 8 && header.SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        if ((extension is ".jpg" or ".jpeg") ? !jpeg : !png)
            throw new ArgumentException("File content does not match its JPG/JPEG/PNG extension.");
        var newKey = await _imageStorage.UploadAsync(stream, fileName, contentType);
        var oldKey = category.ImageStorageKey;
        try {
            category.ImageStorageKey = newKey;
            category.UpdatedAt = DateTime.UtcNow;
            await _categoryRepository.UpdateAsync(category);
            await _unitOfWork.SaveChangesAsync();
        } catch { await _imageStorage.DeleteAsync(newKey); throw; }
        if (!string.IsNullOrWhiteSpace(oldKey)) await _imageStorage.DeleteAsync(oldKey);
        return MapToDetailsDto(category);
    }

    public async Task<bool> RemoveImageAsync(int id)
    {
        var category = await _categoryRepository.GetByIdAsync(id);
        if (category == null) return false;
        if (string.IsNullOrWhiteSpace(category.ImageStorageKey)) return true;
        if (_imageStorage == null) throw new InvalidOperationException("Category image storage is not configured.");
        var oldKey = category.ImageStorageKey;
        category.ImageStorageKey = null;
        category.UpdatedAt = DateTime.UtcNow;
        await _categoryRepository.UpdateAsync(category);
        await _unitOfWork.SaveChangesAsync();
        await _imageStorage.DeleteAsync(oldKey);
        return true;
    }

    public async Task<(Stream Stream, string ContentType)?> GetImageAsync(int id)
    {
        var category = await _categoryRepository.GetByIdAsync(id);
        if (category == null || string.IsNullOrWhiteSpace(category.ImageStorageKey)) return null;
        if (_imageStorage == null) throw new InvalidOperationException("Category image storage is not configured.");
        return await _imageStorage.DownloadAsync(category.ImageStorageKey);
    }

    private static CategoryNavigationDto MapToNavigationDto(Category category)
    {
        return new CategoryNavigationDto
        {
            Id = category.Id,
            Name = category.Name,
            Slug = category.Slug,
            ImageUrl = string.IsNullOrWhiteSpace(category.ImageStorageKey) ? null : $"/api/Categories/{category.Id}/image",

            Children = category.Children
                .Where(c => c.IsActive)
                .Select(MapToNavigationDto)
                .ToList(),

            Products = category.Products
                .Where(p => p.IsActive)
                .Select(p => new CategoryNavigationProductDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    Slug = p.Slug
                })
                .ToList()
        };
    }

    private static CategoryDetailsDto MapToDetailsDto(Category category)
    {
        return new CategoryDetailsDto
        {
            Id = category.Id,
            Name = category.Name,
            Slug = category.Slug,
            Description = category.Description,
            IsActive = category.IsActive,

            ParentCategoryId = category.ParentCategoryId,
            ParentCategoryName = category.ParentCategory?.Name,
            ImageUrl = string.IsNullOrWhiteSpace(category.ImageStorageKey) ? null : $"/api/Categories/{category.Id}/image",

            CreatedAt = category.CreatedAt,
            UpdatedAt = category.UpdatedAt
        };
    }
}
