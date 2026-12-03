using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Interfaces.Repositories;

namespace RashePharma.Infrastructure.Workers;

public sealed class LocalBulkUploadStorageCleanupService : BackgroundService
{
    private readonly TimeSpan _expiry;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LocalBulkUploadStorageCleanupService> _logger;

    public LocalBulkUploadStorageCleanupService(
        IServiceScopeFactory scopeFactory,
        ILogger<LocalBulkUploadStorageCleanupService> logger,
        IConfiguration configuration)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _expiry = TimeSpan.FromHours(Math.Clamp(configuration.GetValue<double?>("BulkUpload:StagingExpiryHours") ?? 24, 1, 24 * 30));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var storage = scope.ServiceProvider.GetRequiredService<IBulkUploadStorageService>();
                var repository = scope.ServiceProvider.GetRequiredService<IBulkUploadRepository>();
                var activeFileUrls = await repository.GetActiveStagedFileUrlsAsync(stoppingToken);
                await storage.CleanupExpiredUploadsAsync(_expiry, activeFileUrls, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Local bulk-upload temporary-file cleanup failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
