using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetUpdatedTemplates;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class GetUpdatedTemplatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/print/templates",
                async ([FromQuery] int sinceVersion, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetUpdatedTemplates.Query(sinceVersion), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("GetUpdatedTemplates")
            .Produces<ApiResult<GetUpdatedTemplates.Response>>()
            .WithSummary("Print Service sync: templates with version > sinceVersion.");
    }
}
