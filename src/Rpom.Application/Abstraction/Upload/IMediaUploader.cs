namespace Rpom.Application.Abstraction.Upload;

public interface IMediaUploader
{
    /// <summary>
    ///     Upload a file to cloud storage and return the public URL + metadata.
    /// </summary>
    Task<MediaUploadResult> UploadAsync(
        Stream fileStream,
        string fileName,
        string contentType,
        CancellationToken ct = default);
}

public sealed record MediaUploadResult(
    string Url,
    string PublicId,
    int Width,
    int Height,
    long Bytes);
