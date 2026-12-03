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
            Assert.True(File.Exists(Path.Combine(rootPath, "bulk-metadata", $"{Path.GetFileNameWithoutExtension(target.BlobName)}.json")));
            var (stream, _) = await storage.DownloadAsync(target.FileUrl);
            await using (stream)
            {
                using var output = new MemoryStream();
                await stream.CopyToAsync(output);
                Assert.Equal(contents, output.ToArray());
            }

            await storage.CompleteStagedUploadAsync(target.BlobName);
            Assert.False(File.Exists(Path.Combine(rootPath, "bulk-metadata", $"{Path.GetFileNameWithoutExtension(target.BlobName)}.json")));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task Successful_chunk_refreshes_activity_and_expired_abandoned_upload_is_cleaned()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"rashe-upload-{Guid.NewGuid():N}");
        var storage = new LocalFileBulkUploadStorageService(new LocalFileStorageRoot(rootPath));
        try
        {
            var active = await storage.CreateUploadTargetAsync("active.xlsx", 8);
            var stale = await storage.CreateUploadTargetAsync("stale.xlsx", 8);
            await storage.WriteUploadChunkAsync(active.BlobName, 0, 8,
                new MemoryStream(new byte[] { 0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4 }));
            Assert.True(await storage.VerifyStagedFileAsync(active.BlobName, 8));

            var activeId = Path.GetFileNameWithoutExtension(active.BlobName);
            var activeManifest = Path.Combine(rootPath, "bulk-metadata", $"{activeId}.json");
            var activeStaged = Path.Combine(rootPath, "bulk-staging", active.BlobName);
            var activeChunk = Path.Combine(rootPath, "bulk-chunks", activeId, "00000000.part");
            var staleManifest = Path.Combine(rootPath, "bulk-metadata", $"{Path.GetFileNameWithoutExtension(stale.BlobName)}.json");
            File.SetLastWriteTimeUtc(staleManifest, DateTime.UtcNow.AddDays(-2));
            foreach (var path in new[] { activeManifest, activeStaged, activeChunk })
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));

            await storage.CleanupExpiredUploadsAsync(TimeSpan.FromHours(24), new HashSet<string> { active.FileUrl });

            Assert.True(File.Exists(Path.Combine(rootPath, "bulk-metadata", $"{Path.GetFileNameWithoutExtension(active.BlobName)}.json")));
            Assert.True(File.Exists(activeStaged));
            Assert.False(File.Exists(staleManifest));
        }
        finally { if (Directory.Exists(rootPath)) Directory.Delete(rootPath, recursive: true); }
    }

    [Fact]
    public async Task Simultaneous_chunks_for_same_upload_are_serialized_and_different_chunks_can_complete()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"rashe-upload-{Guid.NewGuid():N}");
        var storage = new LocalFileBulkUploadStorageService(new LocalFileStorageRoot(rootPath));
        try
        {
            var contents = new byte[LocalFileBulkUploadStorageService.ChunkSizeBytes + 1];
            contents[0] = 0x50; contents[1] = 0x4B; contents[2] = 0x03; contents[3] = 0x04;
            var target = await storage.CreateUploadTargetAsync("parallel.xlsx", contents.Length);
            var first = Enumerable.Repeat((byte)0x31, LocalFileBulkUploadStorageService.ChunkSizeBytes).ToArray();
            first[0] = 0x50; first[1] = 0x4B; first[2] = 0x03; first[3] = 0x04;
            var replacement = Enumerable.Repeat((byte)0x42, LocalFileBulkUploadStorageService.ChunkSizeBytes).ToArray();
            replacement[0] = 0x50; replacement[1] = 0x4B; replacement[2] = 0x03; replacement[3] = 0x04;

            await Task.WhenAll(
                storage.WriteUploadChunkAsync(target.BlobName, 0, contents.Length, new MemoryStream(first)),
                storage.WriteUploadChunkAsync(target.BlobName, 0, contents.Length, new MemoryStream(replacement)),
                storage.WriteUploadChunkAsync(target.BlobName, 1, contents.Length, new MemoryStream(new byte[] { 0x7A })));

            Assert.True(await storage.VerifyStagedFileAsync(target.BlobName, contents.Length));
            var (stream, _) = await storage.DownloadAsync(target.FileUrl);
            await using (stream)
            {
                Assert.Equal(contents.Length, stream.Length);
                var header = new byte[4];
                _ = await stream.ReadAsync(header);
                Assert.Equal(new byte[] { 0x50, 0x4B, 0x03, 0x04 }, header);
            }

            await storage.CompleteStagedUploadAsync(target.BlobName);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "bulk-chunks", Path.GetFileNameWithoutExtension(target.BlobName))));
        }
        finally { if (Directory.Exists(rootPath)) Directory.Delete(rootPath, recursive: true); }
    }

    [Fact]
    public async Task Cleanup_skips_an_upload_while_a_chunk_is_being_written()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"rashe-upload-{Guid.NewGuid():N}");
        var storage = new LocalFileBulkUploadStorageService(new LocalFileStorageRoot(rootPath));
        try
        {
            var target = await storage.CreateUploadTargetAsync("active.xlsx", 8);
            var manifest = Path.Combine(rootPath, "bulk-metadata", $"{Path.GetFileNameWithoutExtension(target.BlobName)}.json");
            var delayed = new DelayedReadStream(new byte[] { 0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4 });
            var write = storage.WriteUploadChunkAsync(target.BlobName, 0, 8, delayed);
            await delayed.ReadStarted;
            File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow.AddDays(-2));

            await storage.CleanupExpiredUploadsAsync(TimeSpan.FromHours(24), new HashSet<string>());

            Assert.True(File.Exists(manifest));
            delayed.Release();
            await write;
        }
        finally { if (Directory.Exists(rootPath)) Directory.Delete(rootPath, recursive: true); }
    }

    private sealed class DelayedReadStream(byte[] bytes) : Stream
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _position;
        public Task ReadStarted => _started.Task;
        public void Release() => _release.TrySetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => bytes.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            var count = Math.Min(buffer.Length, bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
