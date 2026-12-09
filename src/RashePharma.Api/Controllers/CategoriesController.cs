using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RashePharma.Application.DTOs.Categories;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CategoriesController : ControllerBase
{
    private readonly ICategoryService _categoryService;

    public CategoriesController(ICategoryService categoryService)
    {
        _categoryService = categoryService;
    }

    // =========================
    // PUBLIC APIs
    // =========================

    [HttpGet]
    public async Task<ActionResult<List<CategoryListDto>>> GetAll()
    {
        var categories = await _categoryService.GetAllAsync();

        return Ok(categories);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<CategoryDetailsDto>> GetById(int id)
    {
        var category = await _categoryService.GetByIdAsync(id);

        if (category == null)
            return NotFound();

        return Ok(category);
    }

    [HttpGet("slug/{slug}")]
    public async Task<ActionResult<CategoryDetailsDto>> GetBySlug(
        string slug)
    {
        var category = await _categoryService.GetBySlugAsync(slug);

        if (category == null)
            return NotFound();

        return Ok(category);
    }

    [HttpGet("navigation")]
    public async Task<IActionResult> GetNavigation()
    {
        var categories = await _categoryService.GetNavigationAsync();

        return Ok(categories);
    }


    [HttpGet("{id:int}/image")]
    public async Task<IActionResult> GetImage(int id)
    {
        try {
            var image = await _categoryService.GetImageAsync(id);
            return image == null ? NotFound() : File(image.Value.Stream, image.Value.ContentType, enableRangeProcessing: true);
        }
        catch (FileNotFoundException) { return NotFound(); }
        catch (ArgumentException) { return NotFound(); }
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("{id:int}/image")]
    [RequestSizeLimit(5 * 1024 * 1024)]
    public async Task<ActionResult<CategoryDetailsDto>> UploadImage(int id, IFormFile? file)
    {
        if (file == null || file.Length == 0) return BadRequest(new { message = "Image file is required." });
        if (file.Length > 5 * 1024 * 1024) return BadRequest(new { message = "Image size cannot exceed 5 MB." });
        try {
            await using var stream = file.OpenReadStream();
            var category = await _categoryService.UploadImageAsync(id, stream, file.FileName, file.ContentType);
            return category == null ? NotFound() : Ok(category);
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("{id:int}/image")]
    public async Task<IActionResult> RemoveImage(int id)
    {
        var removed = await _categoryService.RemoveImageAsync(id);
        return removed ? NoContent() : NotFound();
    }

    // =========================
    // ADMIN APIs
    // =========================

    [Authorize(Roles = "Admin")]
    [HttpPost]
    public async Task<ActionResult<CategoryDetailsDto>> Create(
        CategoryCreateDto dto)
    {
        var category = await _categoryService.CreateAsync(dto);

        return CreatedAtAction(
            nameof(GetById),
            new { id = category.Id },
            category);
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("{id:int}")]
    public async Task<ActionResult<CategoryDetailsDto>> Update(
        int id,
        CategoryUpdateDto dto)
    {
        var category = await _categoryService.UpdateAsync(id, dto);

        if (category == null)
            return NotFound();

        return Ok(category);
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        try
        {
            var deleted = await _categoryService.DeleteAsync(id);

            if (!deleted)
                return NotFound();

            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                message = ex.Message
            });
        }
    }
}