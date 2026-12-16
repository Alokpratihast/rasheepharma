using Microsoft.Extensions.Logging;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;
using RashePharma.Domain.Entities.BulkUpload;
using RashePharma.Domain.Enums;
namespace RashePharma.Application.Services;

public class BulkUploadService : IBulkUploadService
{
    private const string ExcelFileType = "Excel";
    private const string ImageFileType = "Image";
    private const string UsdCurrency = "USD";
    private const long MaxExcelFileSize = 50L * 1024 * 1024;
    private const long MaxImageFileSize = 1024L * 1024 * 1024;
    private const long MaxBatchSize = 10L * 1024 * 1024 * 1024;
    private const int MaxImageCount = 1000;
    private readonly IBulkUploadRepository _bulkUploadRepository;
    private readonly IProductRepository _productRepository;
    private readonly IProductVariantRepository _variantRepository;
    private readonly IProductImageRepository _imageRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IBulkUploadStorageService _bulkUploadStorageService;
    private readonly IImageStorageService _imageStorageService;
    private readonly IBulkUploadExcelParser _excelParser;
    private readonly IExchangeRateService _exchangeRateService;
    private readonly ILogger<BulkUploadService> _logger;
    private readonly IBulkUploadDispatchOutboxRepository _dispatchOutboxRepository;
    private readonly IBulkUploadDispatchSignal? _dispatchSignal;
    /// <summary>Initializes the service with repositories and infrastructure dependencies used by bulk upload.</summary>
    public BulkUploadService(
        IBulkUploadRepository bulkUploadRepository,
        IProductRepository productRepository,
        IProductVariantRepository variantRepository,
        IProductImageRepository imageRepository,
        ICategoryRepository categoryRepository,
        IUnitOfWork unitOfWork,
        IBulkUploadStorageService bulkUploadStorageService,
        IImageStorageService imageStorageService,
        IBulkUploadExcelParser excelParser,
        IExchangeRateService exchangeRateService,
        ILogger<BulkUploadService> logger,
        IBulkUploadDispatchOutboxRepository dispatchOutboxRepository,
        IBulkUploadDispatchSignal? dispatchSignal = null)
    {
        _bulkUploadRepository = bulkUploadRepository;
        _productRepository = productRepository;
        _variantRepository = variantRepository;
        _imageRepository = imageRepository;
        _categoryRepository = categoryRepository;
        _unitOfWork = unitOfWork;
        _bulkUploadStorageService = bulkUploadStorageService;
        _imageStorageService = imageStorageService;
        _excelParser = excelParser;
        _exchangeRateService = exchangeRateService;
        _logger = logger;
        _dispatchOutboxRepository = dispatchOutboxRepository ?? throw new ArgumentNullException(nameof(dispatchOutboxRepository));
        _dispatchSignal = dispatchSignal;
    }
    /// <summary>
    /// Rejects metadata-only job creation. A Pending job must never be visible
    /// to the worker until its complete file manifest has been persisted.
    /// </summary>
    [Obsolete("Use CreateJobFromStagedFilesAsync or the stream-based overload so the job has a complete file manifest.")]
    public Task<int> CreateJobAsync(
        string fileName,
        CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException(
            "A bulk upload job cannot be created from a file name alone. Upload and verify the files first.");
    }
    /// <summary>Creates a job and stores the Excel workbook and uploaded image files.</summary>
    public async Task<int> CreateJobAsync(
        Stream excelStream,
        string excelFileName,
        IReadOnlyCollection<BulkUploadFileInput> files,
        CancellationToken cancellationToken = default)
    {
        var uploadedUrls = new List<string>();
        try
        {
            var excelFileSize = excelStream.Length;
            var excelUrl = await _bulkUploadStorageService.UploadAsync(
                excelStream, excelFileName,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            uploadedUrls.Add(excelUrl);

            var job = new BulkUploadJob
            {
                FileName = excelFileName,
                Status = BulkUploadStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };
            job.Files.Add(new BulkUploadFile
            {
                OriginalFileName = excelFileName,
                BlobName = Path.GetFileName(new Uri(excelUrl).AbsolutePath),
                FileUrl = excelUrl,
                FileType = ExcelFileType,
                ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                FileSize = excelFileSize
            });

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileUrl = await _bulkUploadStorageService.UploadAsync(
                    file.Stream, file.FileName, file.ContentType);
                uploadedUrls.Add(fileUrl);
                job.Files.Add(new BulkUploadFile
                {
                    OriginalFileName = file.FileName,
                    BlobName = Path.GetFileName(new Uri(fileUrl).AbsolutePath),
                    FileUrl = fileUrl,
                    FileType = ImageFileType,
                    ContentType = file.ContentType,
                    FileSize = file.FileSize
                });
            }

            await _bulkUploadRepository.CreateJobAsync(job, cancellationToken);
            await _dispatchOutboxRepository.AddAsync(new BulkUploadDispatchOutbox
            {
                BulkUploadJob = job,
                EventType = "BulkUploadRequested",
                SchemaVersion = 1,
                PayloadJson = "{}"
            }, cancellationToken);
            await _unitOfWork.SaveChangesAsync();
            _dispatchSignal?.NotifyMessageAvailable();
            return job.Id;
        }
        catch
        {
            foreach (var url in uploadedUrls)
            {
                try { await _bulkUploadStorageService.DeleteAsync(url); }
                catch (Exception cleanupException)
                {
                    _logger.LogWarning(cleanupException,
                        "Could not clean up staged bulk-upload blob {FileUrl}.", url);
                }
            }
            throw;
        }
    }

    /// <summary>
    /// Validates an admin's upload manifest and creates private local staging targets.
    /// </summary>
    public async Task<IReadOnlyList<BulkUploadUploadTarget>> CreateUploadTargetsAsync(
        IReadOnlyCollection<BulkUploadFileDescriptor> files,
        CancellationToken cancellationToken = default)
    {
        var normalized = ValidateManifest(files);
        await _bulkUploadStorageService.EnsureContainerExistsAsync(cancellationToken);
        var targets = new List<BulkUploadUploadTarget>(normalized.Count);
        foreach (var file in normalized)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = await _bulkUploadStorageService.CreateUploadTargetAsync(
                file.FileName,
                file.FileSize,
                cancellationToken);
            targets.Add(new BulkUploadUploadTarget(
                file.FileName,
                file.FileType,
                file.FileSize,
                target.BlobName,
                target.UploadUrl));
        }
        return targets;
    }

    public Task WriteUploadChunkAsync(
        string blobName,
        int chunkIndex,
        long expectedFileSize,
        Stream chunk,
        CancellationToken cancellationToken = default)
        => _bulkUploadStorageService.WriteUploadChunkAsync(
            blobName,
            chunkIndex,
            expectedFileSize,
            chunk,
            cancellationToken);
    /// <summary>
    /// Verifies every staged blob before persisting a Pending job. The worker
    /// only claims Pending jobs, so incomplete uploads cannot be processed.
    /// </summary>
    /// <summary>Verifies staged files and creates a Pending job with its complete file manifest.</summary>
    public async Task<int> CreateJobFromStagedFilesAsync(
        IReadOnlyCollection<BulkUploadStagedFileInput> files,
        CancellationToken cancellationToken = default)
    {
        var normalized = ValidateManifest(files);
        try
        {
            foreach (var file in normalized)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var exists = await _bulkUploadStorageService.VerifyStagedFileAsync(
                    file.BlobName,
                    file.FileSize,
                    cancellationToken);
                if (!exists)
                {
                    throw new InvalidOperationException(
                        $"Uploaded file '{file.FileName}' is missing or its size does not match the upload manifest.");
                }
            }
        }
        catch
        {
            // Keep the manifest and any received chunks so the caller can retry
            // completion after fixing an incomplete or interrupted upload.
            throw;
        }
        var excelFile = normalized.Single(file => file.FileType == ExcelFileType);
        var job = new BulkUploadJob
        {
            FileName = excelFile.FileName,
            Status = BulkUploadStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        foreach (var file in normalized)
        {
            job.Files.Add(new BulkUploadFile
            {
                OriginalFileName = file.FileName,
                BlobName = file.BlobName,
                FileUrl = _bulkUploadStorageService.GetStagedFileUrl(file.BlobName),
                FileType = file.FileType,
                ContentType = file.ContentType,
                FileSize = file.FileSize
            });
        }
        // Persist job and its complete file list in one SaveChanges call.
        // Otherwise the worker could claim Pending between two database writes.
        await _bulkUploadRepository.CreateJobAsync(job, cancellationToken);
        await _dispatchOutboxRepository.AddAsync(new BulkUploadDispatchOutbox
        {
            BulkUploadJob = job,
            EventType = "BulkUploadRequested",
            SchemaVersion = 1,
            PayloadJson = "{}"
        }, cancellationToken);
        await _unitOfWork.SaveChangesAsync();
        // The database job and outbox are committed together by the shared
        // DbContext. Only now may temporary manifests/chunks be removed.
        foreach (var file in normalized)
        {
            try
            {
                await _bulkUploadStorageService.CompleteStagedUploadAsync(
                    file.BlobName,
                    cancellationToken);
            }
            catch (Exception cleanupException)
            {
                // SQL is already committed; cleanup can safely be retried by
                // the expiry service, which checks active job references.
                _logger.LogWarning(cleanupException,
                    "Bulk upload job {JobId} was saved but staged-file finalization failed for {BlobName}.",
                    job.Id,
                    file.BlobName);
            }
        }
        _dispatchSignal?.NotifyMessageAvailable();
        return job.Id;
    }
    /// <summary>Validates file count, names, types, sizes, and staging-blob uniqueness.</summary>
    private static List<BulkUploadStagedFileInput> ValidateManifest<T>(
        IReadOnlyCollection<T> files)
    {
        if (files == null || files.Count == 0 || files.Count > MaxImageCount + 1)
        {
            throw new InvalidOperationException(
                $"Upload one .xlsx workbook and no more than {MaxImageCount} images.");
        }
        var normalized = files.Select(file => file switch
        {
            BulkUploadFileDescriptor descriptor => new BulkUploadStagedFileInput(
                descriptor.FileName,
                descriptor.ContentType,
                descriptor.FileSize,
                descriptor.FileType,
                string.Empty),
            BulkUploadStagedFileInput staged => staged,
            _ => throw new InvalidOperationException("Unsupported upload manifest entry.")
        }).ToList();
        if (normalized.Count(file => file.FileType == ExcelFileType) != 1 ||
            normalized.Any(file => file.FileType is not (ExcelFileType or ImageFileType)))
        {
            throw new InvalidOperationException(
                "The upload must contain exactly one Excel file; remaining files must be images.");
        }
        var excel = normalized.Single(file => file.FileType == ExcelFileType);
        if (!string.Equals(Path.GetExtension(excel.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase) ||
            excel.FileSize <= 0 || excel.FileSize > MaxExcelFileSize)
        {
            throw new InvalidOperationException(
                "The workbook must be a non-empty .xlsx file no larger than 50 MiB because the current workbook parser loads it into memory.");
        }
        var images = normalized.Where(file => file.FileType == ImageFileType).ToList();
        if (images.Count > MaxImageCount)
        {
            throw new InvalidOperationException($"A maximum of {MaxImageCount} images is allowed per job.");
        }
        var duplicateNames = images
            .GroupBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1);
        if (duplicateNames)
        {
            throw new InvalidOperationException(
                "Image file names must be unique within a bulk upload because the workbook references images by file name.");
        }
        foreach (var image in images)
        {
            var expectedContentType = image.FileName is null
                ? null
                : Path.GetExtension(image.FileName).ToLowerInvariant() switch
                {
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".png" => "image/png",
                    ".webp" => "image/webp",
                    ".gif" => "image/gif",
                    _ => null
                };
            if (expectedContentType == null || image.FileSize <= 0 || image.FileSize > MaxImageFileSize)
            {
                throw new InvalidOperationException(
                    $"Image '{image.FileName}' must be JPEG, PNG, WebP or GIF and no larger than 1 GiB.");
            }
            if (!string.IsNullOrWhiteSpace(image.ContentType) &&
                !string.Equals(image.ContentType, expectedContentType, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Image '{image.FileName}' has a content type that does not match its extension.");
            }
        }
        if (normalized.Sum(file => file.FileSize) > MaxBatchSize)
        {
            throw new InvalidOperationException("The maximum combined bulk-upload size is 10 GiB.");
        }
        if (normalized.Any(file => string.IsNullOrWhiteSpace(file.FileName) ||
                                   file.FileName != Path.GetFileName(file.FileName)))
        {
            throw new InvalidOperationException("File names must not contain directory paths.");
        }
        if (normalized.Where(file => !string.IsNullOrWhiteSpace(file.BlobName))
            .Select(file => file.BlobName)
            .Distinct(StringComparer.Ordinal)
            .Count() != normalized.Count(file => !string.IsNullOrWhiteSpace(file.BlobName)))
        {
            throw new InvalidOperationException("Each uploaded file must use a unique staging blob.");
        }
        return normalized;
    }
    /// <summary>Processes a claimed job and persists progress only while the supplied claim token remains valid.</summary>
    public async Task ProcessAsync(
        int jobId,
        string claimToken,
        CancellationToken cancellationToken = default)
    {
        var job = await _bulkUploadRepository.GetByIdAsync(
            jobId,
            cancellationToken);
        if (job == null)
        {
            throw new KeyNotFoundException(
                $"Bulk upload job with ID {jobId} was not found.");
        }

        // Verify the claim before performing any processing or database writes.
        if (!await _bulkUploadRepository.IsClaimOwnerAsync(jobId, claimToken, cancellationToken))
        {
            throw new OperationCanceledException(
                $"Bulk upload job {jobId} is no longer owned by this worker.",
                cancellationToken);
        }
        // Diagnostic logging
        _logger.LogInformation(
            "Bulk upload job {JobId}: loaded {FileCount} files",
            job.Id,
            job.Files.Count);
        foreach (var file in job.Files)
        {
            _logger.LogInformation(
                "BulkUpload Job {JobId}: FileType={FileType}, OriginalFileName={FileName}, BlobName={BlobName}",
                job.Id,
                file.FileType,
                file.OriginalFileName,
                file.BlobName);
        }
        if (job.Status == BulkUploadStatus.Completed ||
            job.Status == BulkUploadStatus.CompletedWithErrors)
        {
            return;
        }
        try
        {
            job.Status = BulkUploadStatus.Processing;
            job.StartedAt ??= DateTime.UtcNow;
            job.ErrorMessage = null;
            await SaveProgressAsync(job, claimToken, cancellationToken);
            var excelFile = job.Files
                .FirstOrDefault(file =>
                    file.FileType == ExcelFileType);
            if (excelFile == null)
            {
                throw new InvalidOperationException(
                    "Excel file was not found for this bulk upload job.");
            }
            await using var excelStream =
                await DownloadStagedFileAsync(
                    excelFile.FileUrl,
                    cancellationToken);
            var data = await _excelParser.ParseAsync(
                excelStream,
                cancellationToken);
            var validImageRows = data.Images
                .Where(image =>
                    !string.IsNullOrWhiteSpace(image.ImageFileName))
                .ToList();
            job.TotalRecords =
                data.Products.Count +
                data.Variants.Count +
                validImageRows.Count;
            await SaveProgressAsync(job, claimToken, cancellationToken);
            var inrToUsdRate =
                await _exchangeRateService.GetInrToUsdRateAsync();
            await ProcessProductsAsync(
                job,
                data.Products,
                claimToken,
                cancellationToken);
            await ProcessVariantsAsync(
                job,
                data.Variants,
                inrToUsdRate,
                claimToken,
                cancellationToken);
            await ProcessImagesAsync(
                job,
                data.Images,
                claimToken,
                cancellationToken);
            job.Status = job.ErrorCount > 0
                ? BulkUploadStatus.CompletedWithErrors
                : BulkUploadStatus.Completed;
            job.CompletedAt = DateTime.UtcNow;
            await SaveProgressAsync(
                job,
                claimToken,
                cancellationToken);
            await CleanupStagedFilesAsync(job);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            job.Status = BulkUploadStatus.Failed;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = DateTime.UtcNow;
            _logger.LogError(
                ex,
                "Bulk upload job {JobId} failed during processing.",
                job.Id);
            try
            {
                // A stale worker must not overwrite the status of the current claim owner.
                var failureSaved = await _bulkUploadRepository.UpdateJobIfOwnedAsync(
                    job,
                    claimToken,
                    cancellationToken);

                if (!failureSaved)
                {
                    _logger.LogWarning(
                        "Bulk upload job {JobId} failed after this worker lost ownership; failure status was not overwritten.",
                        job.Id);
                }
                else
                {
                    await CleanupStagedFilesAsync(job);
                }
            }
            catch (Exception saveException)
            {
                // Keep the original processing exception as the one propagated to the worker.
                _logger.LogError(
                    saveException,
                    "Could not persist failure status for bulk upload job {JobId}.",
                    job.Id);
            }

            throw;
        }
    }

    private async Task CleanupStagedFilesAsync(BulkUploadJob job)
    {
        foreach (var file in job.Files)
        {
            try
            {
                await _bulkUploadStorageService.DeleteAsync(file.FileUrl);
            }
            catch (Exception cleanupException)
            {
                _logger.LogWarning(
                    cleanupException,
                    "Could not clean up staged upload for bulk job {JobId}.",
                    job.Id);
            }
        }
    }
    /// <summary>Returns the public status and progress fields for a bulk-upload job.</summary>
    public async Task<object?> GetStatusAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var job = await _bulkUploadRepository.GetByIdAsync(
            jobId,
            cancellationToken);
        if (job == null)
        {
            return null;
        }
        return new
        {
            job.Id,
            job.FileName,
            Status = job.Status.ToString(),
            job.TotalRecords,
            job.ProcessedRecords,
            job.SuccessCount,
            job.ErrorCount,
            job.ErrorMessage,
            job.CreatedAt,
            job.StartedAt,
            job.CompletedAt
        };
    }
    /// <summary>Validates and inserts or updates product rows, recording row-level errors when needed.</summary>
    private async Task ProcessProductsAsync(
        BulkUploadJob job,
        IReadOnlyList<BulkUploadProductRow> rows,
        string claimToken,
        CancellationToken cancellationToken)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[index];
            try
            {
                if (string.IsNullOrWhiteSpace(row.Slug))
                {
                    throw new InvalidOperationException(
                        "Product slug is required.");
                }
                if (string.IsNullOrWhiteSpace(row.ProductName))
                {
                    throw new InvalidOperationException(
                        "Product name is required.");
                }
                if (string.IsNullOrWhiteSpace(row.Category))
                {
                    throw new InvalidOperationException(
                        "Category is required.");
                }
                var categoryName = row.Category.Trim();
                var requestedCategorySlug = CategorySlug.Create(categoryName);
                if (string.IsNullOrWhiteSpace(requestedCategorySlug))
                {
                    throw new InvalidOperationException(
                        "Category name must contain letters or numbers.");
                }

                // Workbooks contain human-readable category names. Resolve those by
                // name first, while retaining compatibility with existing slug-based
                // workbooks and legacy rows whose slug was saved as the raw name.
                var category = await _categoryRepository.GetByNameAsync(categoryName)
                    ?? await _categoryRepository.GetBySlugAsync(categoryName)
                    ?? await _categoryRepository.GetBySlugAsync(requestedCategorySlug);
                if (category == null)
                {
                    category = new Category
                    {
                        Name = categoryName,
                        Slug = await GetUniqueCategorySlugAsync(requestedCategorySlug),
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    await _categoryRepository.AddAsync(category);
                    // Save the category and progress only if this worker still owns the job.
                    await SaveProgressAsync(job, claimToken, cancellationToken);
                }
                else if (!string.Equals(category.Slug, requestedCategorySlug, StringComparison.Ordinal))
                {
                    category.Slug = await GetUniqueCategorySlugAsync(requestedCategorySlug);
                    category.UpdatedAt = DateTime.UtcNow;
                    await _categoryRepository.UpdateAsync(category);
                    await SaveProgressAsync(job, claimToken, cancellationToken);
                }
                var slug = row.Slug.Trim();
                var product =
                    await _productRepository.GetBySlugAsync(slug);
                if (product == null)
                {
                    product = new Product
                    {
                        Name = row.ProductName.Trim(),
                        Slug = slug,
                        GenericName = row.GenericName,
                        Composition = row.Composition,
                        DosageForm = row.DosageForm,
                        Description = row.Description,
                        Uses = row.Uses,
                        BrandName = row.BrandName,
                        Manufacturer = row.Manufacturer,
                        CategoryId = category.Id,
                        IsActive = row.IsActive,
                        IsFeatured = row.IsFeatured,
                        CreatedAt = DateTime.UtcNow
                    };
                    await _productRepository.AddAsync(product);
                }
                else
                {
                    product.Name = row.ProductName.Trim();
                    product.GenericName = row.GenericName;
                    product.Composition = row.Composition;
                    product.DosageForm = row.DosageForm;
                    product.Description = row.Description;
                    // Older workbooks do not contain the Uses column. Preserve the
                    // existing value for those files; a blank cell in a workbook
                    // that has the column is an explicit clear.
                    if (row.UsesColumnPresent || row.Uses is not null)
                    {
                        product.Uses = row.Uses;
                    }
                    product.BrandName = row.BrandName;
                    product.Manufacturer = row.Manufacturer;
                    product.CategoryId = category.Id;
                    product.IsActive = row.IsActive;
                    product.IsFeatured = row.IsFeatured;
                    product.UpdatedAt = DateTime.UtcNow;
                    await _productRepository.UpdateAsync(product);
                }
                job.ProcessedRecords++;
                job.SuccessCount++;
                await SaveProgressAsync(
                    job,
                    claimToken,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                await AddErrorAsync(
                    job,
                    "Products",
                    index + 2,
                    row.Slug,
                    ex.Message,
                    cancellationToken);
                job.ProcessedRecords++;
                job.ErrorCount++;
                await SaveProgressAsync(
                    job,
                    claimToken,
                    cancellationToken);
            }
        }
    }

    private async Task<string> GetUniqueCategorySlugAsync(string baseSlug)
    {
        if (!await _categoryRepository.ExistsBySlugAsync(baseSlug))
            return baseSlug;

        for (var suffix = 2; ; suffix++)
        {
            var suffixText = $"-{suffix}";
            var candidate = baseSlug[..Math.Min(baseSlug.Length, 200 - suffixText.Length)]
                .TrimEnd('-') + suffixText;

            if (!await _categoryRepository.ExistsBySlugAsync(candidate))
                return candidate;
        }
    }
    /// <summary>Validates and inserts or updates product variants, converting INR prices to USD.</summary>
    private async Task ProcessVariantsAsync(
        BulkUploadJob job,
        IReadOnlyList<BulkUploadVariantRow> rows,
        decimal inrToUsdRate,
        string claimToken,
        CancellationToken cancellationToken)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[index];
            try
            {
                if (string.IsNullOrWhiteSpace(row.ProductSlug))
                {
                    throw new InvalidOperationException(
                        "Product slug is required.");
                }
                if (row.PriceInr <= 0)
                {
                    throw new InvalidOperationException(
                        "Price INR must be greater than zero.");
                }
                if (row.MOQ < 0)
                {
                    throw new InvalidOperationException(
                        "MOQ cannot be negative.");
                }
                if (row.StockQuantity < 0)
                {
                    throw new InvalidOperationException(
                        "Stock quantity cannot be negative.");
                }
                var product =
                    await _productRepository.GetBySlugAsync(
                        row.ProductSlug.Trim());
                if (product == null)
                {
                    throw new InvalidOperationException(
                        $"Product '{row.ProductSlug}' was not found.");
                }
                var usdPrice = Math.Round(
                    row.PriceInr * inrToUsdRate,
                    2,
                    MidpointRounding.AwayFromZero);
                var variants =
                    await _variantRepository.GetByProductIdAsync(
                        product.Id);
                ProductVariant? variant = null;
                if (!string.IsNullOrWhiteSpace(row.SKU))
                {
                    variant = variants.FirstOrDefault(v =>
                        !string.IsNullOrWhiteSpace(v.SKU) &&
                        string.Equals(
                            v.SKU.Trim(),
                            row.SKU.Trim(),
                            StringComparison.OrdinalIgnoreCase));
                }
                if (variant == null)
                {
                    variant = variants.FirstOrDefault(v =>
                        string.Equals(
                            v.Strength?.Trim(),
                            row.Strength?.Trim(),
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(
                            v.PackSize?.Trim(),
                            row.PackSize?.Trim(),
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(
                            v.UnitType?.Trim(),
                            row.UnitType?.Trim(),
                            StringComparison.OrdinalIgnoreCase));
                }
                if (variant == null)
                {
                    variant = new ProductVariant
                    {
                        ProductId = product.Id,
                        Strength = row.Strength,
                        PackSize = row.PackSize,
                        Price = usdPrice,
                        Currency = UsdCurrency,
                        MOQ = row.MOQ,
                        UnitType = row.UnitType,
                        SKU = row.SKU,
                        StockQuantity = row.StockQuantity,
                        IsActive = row.IsActive,
                        CreatedAt = DateTime.UtcNow
                    };
                    await _variantRepository.AddAsync(variant);
                }
                else
                {
                    variant.Strength = row.Strength;
                    variant.PackSize = row.PackSize;
                    variant.Price = usdPrice;
                    variant.Currency = UsdCurrency;
                    variant.MOQ = row.MOQ;
                    variant.UnitType = row.UnitType;
                    variant.SKU = row.SKU;
                    variant.StockQuantity = row.StockQuantity;
                    variant.IsActive = row.IsActive;
                    variant.UpdatedAt = DateTime.UtcNow;
                    await _variantRepository.UpdateAsync(variant);
                }
                job.ProcessedRecords++;
                job.SuccessCount++;
                await SaveProgressAsync(
                    job,
                    claimToken,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                await AddErrorAsync(
                    job,
                    "Variants",
                    index + 2,
                    row.ProductSlug,
                    ex.Message,
                    cancellationToken);
                job.ProcessedRecords++;
                job.ErrorCount++;
                await SaveProgressAsync(
                    job,
                    claimToken,
                    cancellationToken);
            }
        }
    }
    /// <summary>Matches staged images to products, uploads image content, and records image rows or errors.</summary>
    private async Task ProcessImagesAsync(
        BulkUploadJob job,
        IReadOnlyList<BulkUploadImageRow> rows,
        string claimToken,
        CancellationToken cancellationToken)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[index];
            if (string.IsNullOrWhiteSpace(row.ImageFileName))
            {
                continue;
            }
            try
            {
                if (string.IsNullOrWhiteSpace(row.ProductSlug))
                {
                    throw new InvalidOperationException(
                        "Product slug is required.");
                }
                var product =
                    await _productRepository.GetBySlugAsync(
                        row.ProductSlug.Trim());
                if (product == null)
                {
                    throw new InvalidOperationException(
                        $"Product '{row.ProductSlug}' was not found.");
                }
                var stagedFile = job.Files.FirstOrDefault(file =>
                    file.FileType == ImageFileType &&
                    string.Equals(
                        file.OriginalFileName.Trim(),
                        row.ImageFileName.Trim(),
                        StringComparison.OrdinalIgnoreCase));
                if (stagedFile == null)
                {
                    throw new InvalidOperationException(
                        $"Image file '{row.ImageFileName}' was not uploaded.");
                }
                await using var stagedStream =
                    await DownloadStagedFileAsync(
                        stagedFile.FileUrl,
                        cancellationToken);
                var imageUrl = await _imageStorageService.UploadAsync(
                    stagedStream,
                    stagedFile.OriginalFileName,
                    stagedFile.ContentType);
                List<ProductImage> existingImages;
                try
                {
                    existingImages = await _imageRepository.GetByProductIdAsync(product.Id);
                }
                catch (Exception repositoryException)
                {
                    await TryDeleteUnpersistedImageBlobAsync(imageUrl);
                    throw new IOException(
                        $"Could not load existing product images after uploading the new image: {repositoryException.Message}",
                        repositoryException);
                }

                var previousPrimaryStates = existingImages.ToDictionary(
                    existingImage => existingImage,
                    existingImage => existingImage.IsPrimary);
                var hasPrimaryImage =
                    existingImages.Any(image => image.IsPrimary);
                var shouldBePrimary =
                    row.IsPrimary || !hasPrimaryImage;
                if (shouldBePrimary)
                {
                    foreach (var existingImage in existingImages)
                    {
                        existingImage.IsPrimary = false;
                    }
                }
                var image = new ProductImage
                {
                    ProductId = product.Id,
                    ImageUrl = imageUrl,
                    AltText = row.AltText,
                    IsPrimary = shouldBePrimary,
                    DisplayOrder = row.DisplayOrder
                };
                try
                {
                    await _imageRepository.AddAsync(image);
                }
                catch (Exception addException)
                {
                    foreach (var (existingImage, wasPrimary) in previousPrimaryStates)
                    {
                        existingImage.IsPrimary = wasPrimary;
                    }

                    try
                    {
                        await _imageRepository.DeleteAsync(image);
                    }
                    catch (Exception detachException)
                    {
                        _logger.LogError(
                            detachException,
                            "Could not detach product image after AddAsync failed for blob {ImageUrl}; leaving the blob untouched.",
                            imageUrl);
                        throw new OperationCanceledException(
                            "Could not safely detach the image after AddAsync failed.",
                            addException,
                            cancellationToken);
                    }

                    await TryDeleteUnpersistedImageBlobAsync(imageUrl);
                    throw new IOException(
                        "Could not stage the product image database record.",
                        addException);
                }

                job.ProcessedRecords++;
                job.SuccessCount++;

                try
                {
                    await SaveProgressAsync(job, claimToken, cancellationToken);
                }
                catch (Exception persistenceException)
                {
                    // A failed response can be ambiguous: SQL may have committed before
                    // the connection failed. Never delete a blob until a fresh query proves
                    // that its ProductImage row is absent.
                    List<ProductImage> persistedImages;
                    try
                    {
                        persistedImages = await _imageRepository.GetByProductIdAsync(product.Id);
                    }
                    catch (Exception verificationException)
                    {
                        _logger.LogError(
                            verificationException,
                            "Could not verify persistence for uploaded image {ImageUrl}; leaving blob untouched to avoid deleting a committed image.",
                            imageUrl);

                        // Stop this processing scope. A later progress save must not flush
                        // the uncertain image or its primary-image changes.
                        throw new OperationCanceledException(
                            "Could not verify image persistence after a failed database save.",
                            persistenceException,
                            cancellationToken);
                    }

                    if (persistedImages.Any(savedImage =>
                        string.Equals(savedImage.ImageUrl, imageUrl, StringComparison.Ordinal)))
                    {
                        // The transaction committed even though the caller observed an error.
                        _logger.LogWarning(
                            persistenceException,
                            "Image {ImageUrl} was committed despite a persistence exception; retaining its blob.",
                            imageUrl);
                    }
                    else
                    {
                        // The row was not committed, so undo the optimistic success counters.
                        // The row-error handler below will count it once as a failure.
                        job.ProcessedRecords--;
                        job.SuccessCount--;

                        foreach (var (existingImage, wasPrimary) in previousPrimaryStates)
                        {
                            existingImage.IsPrimary = wasPrimary;
                        }

                        try
                        {
                            // Remove/detach the pending ProductImage so a subsequent row-error
                            // save cannot accidentally persist an image whose blob is deleted.
                            await _imageRepository.DeleteAsync(image);
                        }
                        catch (Exception detachException)
                        {
                            _logger.LogError(
                                detachException,
                                "Could not detach uncommitted ProductImage for blob {ImageUrl}.",
                                imageUrl);
                            throw new OperationCanceledException(
                                "Could not safely detach an uncommitted image after persistence failure.",
                                persistenceException,
                                cancellationToken);
                        }

                        try
                        {
                            await _imageStorageService.DeleteAsync(imageUrl);
                        }
                        catch (Exception cleanupException)
                        {
                            // Keep the original persistence exception as the row failure.
                            // The orphan can be reconciled later without risking DB data loss.
                            _logger.LogError(
                                cleanupException,
                                "Could not delete orphaned product image blob {ImageUrl}.",
                                imageUrl);
                        }

                        System.Runtime.ExceptionServices.ExceptionDispatchInfo
                            .Capture(persistenceException)
                            .Throw();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidOperationException ex)
            {
                await AddErrorAsync(
                    job,
                    "Images",
                    index + 2,
                    row.ProductSlug,
                    ex.Message,
                    cancellationToken);
                job.ProcessedRecords++;
                job.ErrorCount++;
                await SaveProgressAsync(
                    job,
                    claimToken,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                await AddErrorAsync(
                    job,
                    "Images",
                    index + 2,
                    row.ProductSlug,
                    ex.Message,
                    cancellationToken);
                job.ProcessedRecords++;
                job.ErrorCount++;
                await SaveProgressAsync(
                    job,
                    claimToken,
                    cancellationToken);
            }
        }
    }
    private async Task TryDeleteUnpersistedImageBlobAsync(string imageUrl)
    {
        try
        {
            await _imageStorageService.DeleteAsync(imageUrl);
        }
        catch (Exception cleanupException)
        {
            _logger.LogError(
                cleanupException,
                "Could not clean up product image blob {ImageUrl} after a pre-persistence failure.",
                imageUrl);
        }
    }

    /// <summary>Downloads a staged file stream for parsing or image processing.</summary>
    private async Task<Stream> DownloadStagedFileAsync(
        string fileUrl,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result =
            await _bulkUploadStorageService.DownloadAsync(fileUrl);
        return result.Stream;
    }
    /// <summary>Adds a row-level validation or processing error to the current unit of work.</summary>
    private async Task AddErrorAsync(
        BulkUploadJob job,
        string sheetName,
        int rowNumber,
        string? productSlug,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var error = new BulkUploadError
        {
            BulkUploadJobId = job.Id,
            SheetName = sheetName,
            RowNumber = rowNumber,
            ProductSlug = productSlug,
            ErrorMessage = errorMessage,
            CreatedAt = DateTime.UtcNow
        };
        // SaveProgressAsync commits this error with the row counters.
        await _bulkUploadRepository.AddErrorAsync(
            error,
            cancellationToken);
    }
    /// <summary>Checks cancellation and claim ownership, then atomically saves tracked changes through the repository.</summary>
    private async Task SaveProgressAsync(
        BulkUploadJob job,
        string claimToken,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var updated = await _bulkUploadRepository.UpdateJobIfOwnedAsync(
            job,
            claimToken,
            cancellationToken);

        if (!updated)
        {
            throw new OperationCanceledException(
                $"Bulk upload job {job.Id} is no longer owned by this worker.",
                cancellationToken);
        }
    }
}
