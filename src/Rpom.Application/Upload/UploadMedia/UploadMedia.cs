using FluentValidation;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Upload;
using Rpom.Domain.Common;

namespace Rpom.Application.Upload.UploadMedia;

public static class UploadMedia
{
    public sealed record Command(
        Stream FileStream,
        string FileName,
        string ContentType) : ICommand<Response>;

    public sealed record Response(
        string Url,
        string PublicId,
        int Width,
        int Height,
        long Bytes);

    internal sealed class Validator : AbstractValidator<Command>
    {
        private static readonly HashSet<string> AllowedImageTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "image/jpeg", "image/png", "image/webp", "image/gif"
        };

        private static readonly HashSet<string> AllowedVideoTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "video/mp4", "video/webm"
        };

        public Validator()
        {
            RuleFor(c => c.FileName)
                .NotEmpty().WithMessage("File name is required.");

            RuleFor(c => c.ContentType)
                .NotEmpty()
                .Must(ct => AllowedImageTypes.Contains(ct) || AllowedVideoTypes.Contains(ct))
                .WithMessage("Only images (jpg, png, webp, gif) and videos (mp4, webm) are allowed.");
        }
    }

    internal sealed class Handler(IMediaUploader uploader) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command command, CancellationToken ct)
        {
            var result = await uploader.UploadAsync(
                command.FileStream,
                command.FileName,
                command.ContentType,
                ct);

            return Result.Success(new Response(
                result.Url,
                result.PublicId,
                result.Width,
                result.Height,
                result.Bytes));
        }
    }
}
