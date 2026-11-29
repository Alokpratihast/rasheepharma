using RashePharma.Infrastructure.Services;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class LocalFileBulkUploadStorageServiceTests
{
    [Fact]
    public async Task VerifyStagedFileAsync_ValidatesAssembledFileUsingOriginalExtension()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"rashe-upload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootPath);

        try
        {
            var storage = new LocalFileBulkUploadStorageService(new LocalFileStorageRoot(rootPath));
            var contents = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x10, 0x20, 0x30, 0x40 };
            var target = await storage.CreateUploadTargetAsync("products.xlsx", contents.Length);

            await storage.WriteUploadChunkAsync(
                target.BlobName,
                chunkIndex: 0,
                expectedFileSize: contents.Length,
                chunk: new MemoryStream(contents));

            var verified = await storage.VerifyStagedFileAsync(target.BlobName, contents.Length);

            Assert.True(verified);
            var (stream, _) = await storage.DownloadAsync(target.FileUrl);
            await using (stream)
            {
                using var output = new MemoryStream();
                await stream.CopyToAsync(output);
                Assert.Equal(contents, output.ToArray());
            }
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }
}
