using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Upload.UploadMedia;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Upload;

internal sealed class UploadMediaEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/erp/upload/media",
                async ([FromForm] IFormFile file, ISender sender, CancellationToken ct) =>
                {
                    if (file is null || file.Length == 0)
                        return Microsoft.AspNetCore.Http.Results.BadRequest(new { title = "No file provided." });

                    var isVideo = file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
                    var maxSize = isVideo ? 20L * 1024 * 1024 : 5L * 1024 * 1024;

                    if (file.Length > maxSize)
                        return Microsoft.AspNetCore.Http.Results.BadRequest(new
                        {
                            title = isVideo ? "Video tối đa 20MB." : "Ảnh tối đa 5MB."
                        });

                    using var ms = new MemoryStream();
                    await file.CopyToAsync(ms, ct);
                    ms.Position = 0;

                    Result<UploadMedia.Response> result = await sender.Send(
                        new UploadMedia.Command(ms, file.FileName, file.ContentType), ct);

                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.MasterDataManage)
            .DisableAntiforgery()
            .WithTags("Upload")
            .WithName("UploadMedia")
            .Produces<ApiResult<UploadMedia.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Upload image or video to Cloudinary (signed, server-side).");
    }
}
