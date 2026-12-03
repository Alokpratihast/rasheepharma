using Microsoft.AspNetCore.Mvc;
using RashePharma.Api.Controllers;
using RashePharma.Application.Interfaces.Services;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class BulkUploadControllerValidationTests
{
    [Theory]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task CreateUploadTargets_MapsInvalidInputToGenericBadRequest(Type exceptionType)
    {
        var service = new ThrowingBulkUploadService((Exception)Activator.CreateInstance(exceptionType)!);
        var controller = new BulkUploadController(service);
        var request = new CreateBulkUploadTargetsRequest(
            new BulkUploadFileRequest("products.xlsx", "application/test", 100), null);

        var result = Assert.IsType<BadRequestObjectResult>(
            await controller.CreateUploadTargets(request, CancellationToken.None));

        var message = result.Value!.GetType().GetProperty("Message")!.GetValue(result.Value);
        Assert.Equal("Upload metadata is invalid.", message);
    }

    private sealed class ThrowingBulkUploadService(Exception failure) : IBulkUploadService
    {
        public Task<IReadOnlyList<BulkUploadUploadTarget>> CreateUploadTargetsAsync(
            IReadOnlyCollection<BulkUploadFileDescriptor> files, CancellationToken cancellationToken = default)
            => Task.FromException<IReadOnlyList<BulkUploadUploadTarget>>(failure);

        public Task<int> CreateJobAsync(string fileName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> CreateJobAsync(Stream excelStream, string excelFileName, IReadOnlyCollection<BulkUploadFileInput> files, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task WriteUploadChunkAsync(string blobName, int chunkIndex, long expectedFileSize, Stream chunk, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> CreateJobFromStagedFilesAsync(IReadOnlyCollection<BulkUploadStagedFileInput> files, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ProcessAsync(int jobId, string claimToken, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<object?> GetStatusAsync(int jobId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
