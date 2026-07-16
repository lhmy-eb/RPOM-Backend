using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.ScheduleTemplates.ListScheduleTemplates;

namespace Rpom.Api.Endpoints.Erp.ScheduleTemplates;

internal sealed class ListScheduleTemplatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/schedule-templates",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListScheduleTemplates.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleView)
            .WithTags("ScheduleTemplates")
            .WithName("ListScheduleTemplates")
            .Produces<ApiResult<IReadOnlyList<ListScheduleTemplates.Response>>>(StatusCodes.Status200OK)
            .WithSummary("List active schedule templates (summary rows with line counts).");
    }
}
