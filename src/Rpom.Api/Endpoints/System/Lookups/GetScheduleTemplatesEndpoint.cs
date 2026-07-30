using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Lookups.GetScheduleTemplates;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

internal sealed class GetScheduleTemplatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/schedule-templates", async (ISender sender, CancellationToken ct) =>
            {
                Result<IReadOnlyList<GetScheduleTemplates.TemplateItem>> result =
                    await sender.Send(new GetScheduleTemplates.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization()
            .WithTags("Lookups")
            .WithName("GetScheduleTemplates")
            .Produces<ApiResult<IReadOnlyList<GetScheduleTemplates.TemplateItem>>>()
            .WithSummary("List ALL schedule templates (active + inactive) for selection/management.")
            .WithDescription("Request: none. Response: 200 OK — every template regardless of IsActive.");
    }
}
