using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.UploadPrintTemplate;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.PrintTemplates;

internal sealed class UploadPrintTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/erp/print-templates",
                async ([FromForm] string printType, [FromForm] string name, IFormFile file,
                       ISender sender, CancellationToken ct) =>
                {
                    using var ms = new MemoryStream();
                    await file.CopyToAsync(ms, ct);
                    var result = await sender.Send(
                        new UploadPrintTemplate.Command(printType, name, ms.ToArray()), ct);
                    return result.MatchCreated(r => $"/api/erp/print-templates/{r.Id}");
                })
            .RequireAuthorization(Permissions.PrintTemplateManage)
            .WithTags("PrintTemplates")
            .WithName("UploadPrintTemplate")
            .DisableAntiforgery()
            .Produces<ApiResult<UploadPrintTemplate.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Upload a .repx print template (multipart form: printType, name, file).");
    }
}
