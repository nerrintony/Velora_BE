using Microsoft.AspNetCore.Http.HttpResults;

namespace Velora.Api.Services
{
    public class LocalFileStorageService : IFileStorageService
    {
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<LocalFileStorageService> _logger;
        private const long MaxImageBytes = 5 * 1024 * 1024;
        private const string ProductImagesUrlPrefix = "/images/products/";
        private static readonly HashSet<string> AllowedImageExtensions =
            new(StringComparer.OrdinalIgnoreCase) { ".jpeg", ".jpg", ".png", ".webp" };

        public LocalFileStorageService(IWebHostEnvironment env, ILogger<LocalFileStorageService> logger)
        {
            _env = env;
            logger = _logger;
        }

        public async Task<FileUploadResult> SaveProductImageAsync(IFormFile file, CancellationToken ct = default)
        {
            if (file == null || file.Length == 0)
                return FileUploadResult.Fail("Image file is required.");

            if (file.Length > MaxImageBytes)
                return FileUploadResult.Fail("Image must be 5 MB or smaller.");

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension) || !AllowedImageExtensions.Contains(extension))
                return FileUploadResult.Fail("Only .jpg, .jpeg, .png, and .webp images are allowed.");

            if (!await HasValidImageSignatureAsync(file, extension, ct))
                return FileUploadResult.Fail("File content does not match a supported image format.");

            var uploadDir = GetProductImagesDirectory();
            Directory.CreateDirectory(uploadDir);

            var fileName = $"{Guid.NewGuid():N}{extension}";
            var fullPath = Path.Combine(uploadDir, fileName);

            try
            {
                await using (var targetStream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await file.CopyToAsync(targetStream, ct);
            }
            catch
            {
                if (System.IO.File.Exists(fullPath))
                    System.IO.File.Delete(fullPath);
                throw;
            }
            return FileUploadResult.Success($"{ProductImagesUrlPrefix}{fileName}");
        }

        public Task DeleteProductImageAsync(string? imageUrl, CancellationToken ct= default)
        {
            if (string.IsNullOrWhiteSpace(imageUrl))
                return Task.CompletedTask;

            const string prefix = "/images/products/";
            if (!imageUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return Task.CompletedTask;

            var fileName = Path.GetFileName(imageUrl);
            if (!string.Equals(imageUrl, prefix + fileName, StringComparison.OrdinalIgnoreCase))
                return Task.CompletedTask;

            var fullPath = Path.Combine(GetProductImagesDirectory(), fileName);
            try
            {
                if (System.IO.File.Exists(fullPath))
                    System.IO.File.Delete(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Failed to delete product image file at {Path}.", fullPath);
            }

            return Task.CompletedTask;
        }

        private string GetProductImagesDirectory()
        {
            var webRoot = string.IsNullOrWhiteSpace(_env.WebRootPath)
                ? Path.Combine(_env.ContentRootPath, "wwwroot")
                : _env.WebRootPath;

            return Path.Combine(webRoot, "images", "products");
        }

        private static async Task<bool> HasValidImageSignatureAsync(IFormFile file, string extension, CancellationToken ct)
        {
            await using var stream = file.OpenReadStream();

            switch (extension)
            {
                case ".jpg":
                case ".jpeg":
                    {
                        var header = new byte[3];
                        return await ReadExactBytesAsync(stream, header, ct)
                               && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
                    }
                case ".png":
                    {
                        var header = new byte[8];
                        byte[] pngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
                        return await ReadExactBytesAsync(stream, header, ct)
                               && header.AsSpan().SequenceEqual(pngSig);
                    }
                case ".webp":
                    {
                        var header = new byte[12];
                        if (!await ReadExactBytesAsync(stream, header, ct))
                            return false;

                        return header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 // RIFF
                               && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50; // WEBP
                    }
                default:
                    return false;
            }
        }

        private static async Task<bool> ReadExactBytesAsync(Stream stream, byte[] buffer, CancellationToken ct)
        {
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct);
                if (read == 0)
                    return false;
                totalRead += read;
            }
            return true;
        }

    }
}
