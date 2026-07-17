using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Lookups.GetDocumentTypes;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

internal sealed class GetDocumentTypesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/document-types",
            async (string? direction, ISender sender, CancellationToken ct) =>
            {
                Result<IReadOnlyList<GetDocumentTypes.Response>> result =
                    await sender.Send(new GetDocumentTypes.Query(direction), ct);
                return result.MatchOk();
            })
            .RequireAuthorization()
            .WithTags("Lookups")
            .WithName("GetDocumentTypes")
            .Produces<ApiResult<IReadOnlyList<GetDocumentTypes.Response>>>()
            .WithSummary("List cash voucher document types (reasons) for selection lists.")
            .WithDescription("Request: optional ?direction=RECEIVE|PAYMENT filter. Response: 200 OK — JSON array of GetDocumentTypes.Response.");
    }
}
