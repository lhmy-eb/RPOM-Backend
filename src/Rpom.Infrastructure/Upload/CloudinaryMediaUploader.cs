using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.Extensions.Options;
using Rpom.Application.Abstraction.Upload;

namespace Rpom.Infrastructure.Upload;

internal sealed class CloudinaryMediaUploader : IMediaUploader
{
    private readonly Cloudinary _cloudinary;

    public CloudinaryMediaUploader(IOptions<CloudinarySettings> settings)
    {
        var s = settings.Value;
        var account = new Account(s.CloudName, s.ApiKey, s.ApiSecret);
        _cloudinary = new Cloudinary(account);
        _cloudinary.Api.Secure = true;
    }

    public async Task<MediaUploadResult> UploadAsync(
        Stream fileStream,
        string fileName,
        string contentType,
        CancellationToken ct = default)
    {
        var isVideo = contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);

        if (isVideo)
        {
            var uploadParams = new VideoUploadParams
            {
                File = new FileDescription(fileName, fileStream),
                Folder = "rpom/uploads",
                PublicId = Path.GetFileNameWithoutExtension(fileName) + "_" + Guid.NewGuid().ToString("N")[..8],
                Overwrite = false,
            };

            var result = await _cloudinary.UploadAsync(uploadParams, ct);

            if (result.Error is not null)
                throw new InvalidOperationException($"Cloudinary upload failed: {result.Error.Message}");

            return new MediaUploadResult(
                result.SecureUrl.ToString(),
                result.PublicId,
                (int)result.Width,
                (int)result.Height,
                result.Bytes);
        }
        else
        {
            var uploadParams = new ImageUploadParams
            {
                File = new FileDescription(fileName, fileStream),
                Folder = "rpom/uploads",
                PublicId = Path.GetFileNameWithoutExtension(fileName) + "_" + Guid.NewGuid().ToString("N")[..8],
                Overwrite = false,
            };

            var result = await _cloudinary.UploadAsync(uploadParams, ct);

            if (result.Error is not null)
                throw new InvalidOperationException($"Cloudinary upload failed: {result.Error.Message}");

            return new MediaUploadResult(
                result.SecureUrl.ToString(),
                result.PublicId,
                result.Width,
                result.Height,
                result.Bytes);
        }
    }
}
