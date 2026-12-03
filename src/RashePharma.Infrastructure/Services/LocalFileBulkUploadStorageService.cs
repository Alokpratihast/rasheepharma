using System.Security.Cryptography;
using System.Text.Json;
using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Infrastructure.Services;

/// <summary>Private, chunked local storage shared by the API and bulk worker.</summary>
public sealed class LocalFileBulkUploadStorageService : IBulkUploadStorageService
{
    public const int ChunkSizeBytes = 8 * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xlsx", ".jpg", ".jpeg", ".png", ".webp", ".gif"
    };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int UploadLockStripeCount = 256;

    private readonly LocalFileStorageRoot _storage;

    public LocalFileBulkUploadStorageService(LocalFileStorageRoot storage) => _storage = storage;

    public Task EnsureContainerExistsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = _storage.GetDirectory("bulk-staging");
        _ = _storage.GetDirectory("bulk-metadata");
        _ = _storage.GetDirectory("bulk-chunks");
        _ = _storage.GetDirectory("bulk-locks");
        return Task.CompletedTask;
    }

    public async Task<BulkUploadStorageTarget> CreateUploadTargetAsync(
        string fileName,
        long expectedFileSize,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(Path.GetFileName(fileName)).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension) || expectedFileSize <= 0)
            throw new ArgumentException("Staged file metadata is invalid.", nameof(fileName));

        await EnsureContainerExistsAsync(cancellationToken);
        var blobName = $"{Guid.NewGuid():N}{extension}";
        var id = GetId(blobName);
        var manifest = new UploadManifest
        {
            FileSize = expectedFileSize,
            FileExtension = extension,
            CreatedAtUtc = DateTime.UtcNow
        };
        var manifestPath = GetManifestPath(id);
        await WriteJsonAtomicallyAsync(manifestPath, manifest, cancellationToken);

        var uploadUrl = $"/admin/bulk-upload/files/{Uri.EscapeDataString(blobName)}";
        return new BulkUploadStorageTarget(
            blobName,
            _storage.CreateKey("bulk-staging", blobName),
            uploadUrl);
    }

    public async Task WriteUploadChunkAsync(
        string blobName,
        int chunkIndex,
        long expectedFileSize,
        Stream chunk,
        CancellationToken cancellationToken = default)
    {
        var id = GetId(blobName);
        var manifestPath = GetManifestPath(id);
        await using var uploadLease = await AcquireSharedUploadLeaseAsync(id, cancellationToken);
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException("Bulk upload session has expired or does not exist.");

        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest.FileSize != expectedFileSize)
            throw new InvalidOperationException("Upload size does not match the created upload target.");

        var chunkCount = checked((int)((manifest.FileSize + ChunkSizeBytes - 1) / ChunkSizeBytes));
        if (chunkIndex < 0 || chunkIndex >= chunkCount)
            throw new ArgumentOutOfRangeException(nameof(chunkIndex), "Chunk index is outside the file bounds.");

        var expectedLength = chunkIndex == chunkCount - 1
            ? manifest.FileSize - (long)chunkIndex * ChunkSizeBytes
            : ChunkSizeBytes;
        var chunkDirectory = GetChunkDirectory(id);
        Directory.CreateDirectory(chunkDirectory);
        await using var chunkLease = await AcquireExclusiveFileLeaseAsync(
            Path.Combine(chunkDirectory, $".{chunkIndex:D8}.lock"), cancellationToken);
        var destination = Path.Combine(chunkDirectory, $"{chunkIndex:D8}.part");
        var temporary = Path.Combine(chunkDirectory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await chunk.CopyToAsync(output, 64 * 1024, cancellationToken);
                await output.FlushAsync(cancellationToken);
                if (output.Length != expectedLength)
                    throw new InvalidOperationException($"Chunk {chunkIndex} has an invalid byte length.");
            }

            File.Move(temporary, destination, overwrite: true);
            // Record activity at successful receipt time, rather than when a
            // potentially long chunk stream began writing its temporary file.
            File.SetLastWriteTimeUtc(destination, DateTime.UtcNow);
        }
        finally
        {
            LocalFileStorageRoot.TryDelete(temporary);
        }
    }

    public string GetStagedFileUrl(string blobName) => _storage.CreateKey("bulk-staging", blobName);

    public async Task<bool> VerifyStagedFileAsync(
        string blobName,
        long expectedFileSize,
        CancellationToken cancellationToken = default)
    {
        var id = GetId(blobName);
        await using var uploadLease = await AcquireExclusiveUploadLeaseAsync(id, cancellationToken);
        var destination = _storage.ResolveKey(GetStagedFileUrl(blobName), "bulk-staging");
        if (File.Exists(destination))
        {
            var isValid = new FileInfo(destination).Length == expectedFileSize &&
                          await HasAllowedSignatureAsync(destination, cancellationToken);
            if (isValid && File.Exists(GetManifestPath(id)))
                File.SetLastWriteTimeUtc(GetManifestPath(id), DateTime.UtcNow);
            return isValid;
        }

        var manifestPath = GetManifestPath(id);
        if (!File.Exists(manifestPath)) return false;
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest.FileSize != expectedFileSize) return false;

        var chunkCount = checked((int)((expectedFileSize + ChunkSizeBytes - 1) / ChunkSizeBytes));
        var chunkDirectory = GetChunkDirectory(id);
        if (!Directory.Exists(chunkDirectory)) return false;

        for (var index = 0; index < chunkCount; index++)
        {
            var chunkPath = Path.Combine(chunkDirectory, $"{index:D8}.part");
            var expectedLength = index == chunkCount - 1
                ? expectedFileSize - (long)index * ChunkSizeBytes
                : ChunkSizeBytes;
            if (!File.Exists(chunkPath) || new FileInfo(chunkPath).Length != expectedLength)
                return false;
        }

        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                for (var index = 0; index < chunkCount; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await using var input = new FileStream(
                        Path.Combine(chunkDirectory, $"{index:D8}.part"),
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        64 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await input.CopyToAsync(output, 64 * 1024, cancellationToken);
                }
                await output.FlushAsync(cancellationToken);
            }

            if (new FileInfo(temporary).Length != expectedFileSize ||
                !await HasAllowedSignatureAsync(
                    temporary,
                    cancellationToken,
                    Path.GetExtension(blobName)))
                return false;

            File.Move(temporary, destination, overwrite: true);
            // Keep this short verification-to-commit window alive for one full
            // expiry interval; after SQL commit the DB reference protects it.
            File.SetLastWriteTimeUtc(manifestPath, DateTime.UtcNow);
            return true;
        }
        finally
        {
            LocalFileStorageRoot.TryDelete(temporary);
        }
    }

    public async Task CompleteStagedUploadAsync(string blobName, CancellationToken cancellationToken = default)
    {
        var id = GetId(blobName);
        await using var uploadLease = await AcquireExclusiveUploadLeaseAsync(id, cancellationToken);
        var chunks = GetChunkDirectory(id);
        if (Directory.Exists(chunks)) Directory.Delete(chunks, recursive: true);
        LocalFileStorageRoot.TryDelete(GetManifestPath(id));
    }

    public async Task<string> UploadAsync(Stream fileStream, string fileName, string? contentType)
    {
        var extension = Path.GetExtension(Path.GetFileName(fileName)).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
            throw new ArgumentException("Staged file type is not supported.", nameof(fileName));
        var storedName = $"{Guid.NewGuid():N}{extension}";
        return await _storage.WriteNewFileAsync("bulk-staging", storedName, fileStream);
    }

    public async Task<(Stream Stream, string ContentType)> DownloadAsync(string fileUrl)
    {
        var path = _storage.ResolveKey(fileUrl, "bulk-staging");
        if (!File.Exists(path)) throw new FileNotFoundException("Staged upload file was not found.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return (stream, LocalFileStorageRoot.ContentTypeFor(path));
    }

    public Task DeleteAsync(string fileUrl)
    {
        var path = _storage.ResolveKey(fileUrl, "bulk-staging");
        LocalFileStorageRoot.TryDelete(path);
        var id = GetId(Path.GetFileName(path));
        var chunks = GetChunkDirectory(id);
        if (Directory.Exists(chunks)) Directory.Delete(chunks, recursive: true);
        LocalFileStorageRoot.TryDelete(GetManifestPath(id));
        return Task.CompletedTask;
    }

    public Task CleanupExpiredUploadsAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
        => CleanupExpiredUploadsAsync(maxAge, new HashSet<string>(StringComparer.Ordinal), cancellationToken);

    public async Task CleanupExpiredUploadsAsync(
        TimeSpan maxAge,
        IReadOnlySet<string> activeStagedFileUrls,
        CancellationToken cancellationToken = default)
    {
        var directory = _storage.GetDirectory("bulk-metadata");
        var cutoff = DateTime.UtcNow - maxAge;
        foreach (var manifestPath in Directory.EnumerateFiles(directory, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(manifestPath);
            await using var uploadLease = await TryAcquireExclusiveUploadLeaseAsync(id, cancellationToken);
            if (uploadLease is null) continue; // Active chunk write or final verification.

            var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
            var stagedFileName = $"{id}{manifest.FileExtension}";
            var stagedUrl = _storage.CreateKey("bulk-staging", stagedFileName);
            if (activeStagedFileUrls.Contains(stagedUrl)) continue;

            var chunks = GetChunkDirectory(id);
            var lastActivityUtc = File.GetLastWriteTimeUtc(manifestPath);
            if (Directory.Exists(chunks))
            {
                var latestChunkActivity = Directory.EnumerateFiles(chunks, "*.part")
                    .Select(File.GetLastWriteTimeUtc)
                    .DefaultIfEmpty(DateTime.MinValue)
                    .Max();
                if (latestChunkActivity > lastActivityUtc) lastActivityUtc = latestChunkActivity;
            }
            if (lastActivityUtc > cutoff) continue;

            if (Directory.Exists(chunks)) Directory.Delete(chunks, recursive: true);

            // A completed upload moves out of the chunk directory but keeps its
            // manifest until the job consumes/deletes it. Expiry must remove that
            // assembled staging file too, otherwise abandoned uploads leak disk.
            if (AllowedExtensions.Contains(manifest.FileExtension))
                LocalFileStorageRoot.TryDelete(_storage.GetPath("bulk-staging", stagedFileName));

            LocalFileStorageRoot.TryDelete(manifestPath);
        }

        // Also recover staged files left by a previous process crash after the
        // manifest had already been removed by an older application version.
        foreach (var stagedPath in Directory.EnumerateFiles(_storage.GetDirectory("bulk-staging")))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.GetLastWriteTimeUtc(stagedPath) > cutoff) continue;
            var stagedName = Path.GetFileName(stagedPath);
            if (stagedName.Length > 0 && stagedName[0] == '.' && stagedName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                LocalFileStorageRoot.TryDelete(stagedPath);
                continue;
            }
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(stagedName), "N", out _)) continue;
            var stagedUrl = _storage.CreateKey("bulk-staging", stagedName);
            if (activeStagedFileUrls.Contains(stagedUrl)) continue;
            var id = GetId(stagedName);
            await using var uploadLease = await TryAcquireExclusiveUploadLeaseAsync(id, cancellationToken);
            if (uploadLease is null) continue;
            LocalFileStorageRoot.TryDelete(stagedPath);
        }
    }

    private string GetUploadLockPath(string id)
    {
        var lockDirectory = _storage.GetDirectory("bulk-locks");
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id));
        var stripe = hash[0] % UploadLockStripeCount;
        return Path.Combine(lockDirectory, $"upload-{stripe:D3}.lock");
    }

    private Task<FileStream> AcquireSharedUploadLeaseAsync(string id, CancellationToken cancellationToken)
        => OpenLeaseAsync(GetUploadLockPath(id), FileAccess.Read, FileShare.Read, wait: true, cancellationToken);

    private Task<FileStream> AcquireExclusiveUploadLeaseAsync(string id, CancellationToken cancellationToken)
        => OpenLeaseAsync(GetUploadLockPath(id), FileAccess.ReadWrite, FileShare.None, wait: true, cancellationToken);

    private static Task<FileStream> AcquireExclusiveFileLeaseAsync(string path, CancellationToken cancellationToken)
        => OpenLeaseAsync(path, FileAccess.ReadWrite, FileShare.None, wait: true, cancellationToken);

    private async Task<FileStream?> TryAcquireExclusiveUploadLeaseAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            return await OpenLeaseAsync(GetUploadLockPath(id), FileAccess.ReadWrite, FileShare.None,
                wait: false, cancellationToken);
        }
        catch (IOException) { return null; }
    }

    private static async Task<FileStream> OpenLeaseAsync(
        string path,
        FileAccess access,
        FileShare share,
        bool wait,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, access, share, 1, FileOptions.None); }
            catch (IOException) when (wait) { await Task.Delay(25, cancellationToken); }
        }
    }

    private string GetManifestPath(string id) => _storage.GetPath("bulk-metadata", $"{id}.json");

    private string GetChunkDirectory(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _))
            throw new ArgumentException("Upload identifier is invalid.", nameof(id));
        var directory = Path.GetFullPath(Path.Combine(_storage.GetDirectory("bulk-chunks"), id));
        if (!directory.StartsWith(_storage.GetDirectory("bulk-chunks") + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Upload path is invalid.", nameof(id));
        return directory;
    }

    private static string GetId(string blobName)
    {
        if (string.IsNullOrWhiteSpace(blobName) ||
            !string.Equals(Path.GetFileName(blobName), blobName, StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(blobName), "N", out var id) ||
            !AllowedExtensions.Contains(Path.GetExtension(blobName)))
            throw new ArgumentException("Staging file identifier is invalid.", nameof(blobName));
        return id.ToString("N");
    }

    private static async Task<bool> HasAllowedSignatureAsync(
        string path,
        CancellationToken cancellationToken,
        string? fileExtension = null)
    {
        var extension = (fileExtension ?? Path.GetExtension(path)).ToLowerInvariant();
        var header = new byte[12];
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var read = await stream.ReadAsync(header.AsMemory(), cancellationToken);
        return extension switch
        {
            ".xlsx" => read >= 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04,
            ".jpg" or ".jpeg" => read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".png" => read >= 8 && header.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            ".gif" => read >= 6 && (header.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || header.AsSpan(0, 6).SequenceEqual("GIF89a"u8)),
            ".webp" => read >= 12 && header.AsSpan(0, 4).SequenceEqual("RIFF"u8) && header.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            _ => false
        };
    }

    private static async Task<UploadManifest> ReadManifestAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await JsonSerializer.DeserializeAsync<UploadManifest>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("Upload manifest is invalid.");
    }

    private static async Task WriteJsonAtomicallyAsync(string path, UploadManifest manifest, CancellationToken cancellationToken)
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            File.Move(temporary, path);
        }
        finally
        {
            LocalFileStorageRoot.TryDelete(temporary);
        }
    }

    private sealed class UploadManifest
    {
        public long FileSize { get; set; }
        public string FileExtension { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; }
    }
}
