using Microsoft.EntityFrameworkCore;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;
using RashePharma.Infrastructure.Repositories;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class BulkUploadEntityTrackingTests
{
    [Fact]
    public void Updating_bulk_job_marks_only_job_row_modified()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        using var context = new ApplicationDbContext(options);
        var job = new BulkUploadJob { Id = 42, FileName = "items.xlsx" };
        job.Files.Add(new BulkUploadFile { BulkUploadJobId = 42, BulkUploadJob = job, BlobName = "upload.xlsx" });
        job.Errors.Add(new BulkUploadError { BulkUploadJobId = 42, BulkUploadJob = job, ErrorMessage = "row error" });

        var entry = BulkUploadRepository.SetJobModified(context, job);

        Assert.Equal(EntityState.Modified, entry.State);
        Assert.Equal(EntityState.Detached, context.Entry(job.Files.Single()).State);
        Assert.Equal(EntityState.Detached, context.Entry(job.Errors.Single()).State);
    }

    [Fact]
    public async Task Updating_product_does_not_attach_no_tracking_category_navigation()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        int productId;
        await using (var seedContext = new ApplicationDbContext(options))
        {
            var category = new Category { Name = "Category", Slug = "category", IsActive = true };
            var product = new Product
            {
                Name = "Old name",
                Slug = "product",
                Category = category,
                CategoryId = category.Id,
                IsActive = true
            };
            seedContext.Products.Add(product);
            await seedContext.SaveChangesAsync();
            productId = product.Id;
        }

        await using (var context = new ApplicationDbContext(options))
        {
            var repository = new ProductRepository(context);
            var product = await repository.GetBySlugAsync("product");
            Assert.NotNull(product);
            product!.Name = "Updated name";

            await repository.UpdateAsync(product);

            Assert.Equal(EntityState.Modified, context.Entry(product).State);
            Assert.Equal(EntityState.Detached, context.Entry(product.Category!).State);
            await context.SaveChangesAsync();
        }

        await using var verificationContext = new ApplicationDbContext(options);
        var saved = await verificationContext.Products.AsNoTracking().SingleAsync(x => x.Id == productId);
        Assert.Equal("Updated name", saved.Name);
    }
}
