namespace Velora.Api.Services
{
    public sealed record FileUploadResult(
        bool Succeeded,
        string? Url = null,
        string? ErrorMessage = null)
    {
        public static FileUploadResult Success(string url) => new(true, Url: url);
        public static FileUploadResult Fail(string errorMessage) => new(false, ErrorMessage: errorMessage);
    }

    public interface IFileStorageService
    {
        Task<FileUploadResult> SaveProductImageAsync(IFormFile file, CancellationToken ct = default);
        Task DeleteProductImageAsync(string? imageUrl, CancellationToken ct = default);
    }
}