namespace RashePharma.Application.Interfaces.Services;

public interface ICategoryImageStorageService
{
    Task<string> UploadAsync(Stream fileStream, string fileName, string? contentType);
    Task<(Stream Stream, string ContentType)> DownloadAsync(string imageUrl);
    Task DeleteAsync(string imageUrl);
}