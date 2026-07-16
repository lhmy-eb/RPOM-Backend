using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.ScheduleTemplates.GetScheduleTemplate;

namespace Rpom.Api.Endpoints.Erp.ScheduleTemplates;

internal sealed class GetScheduleTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/schedule-templates/{id:int}",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetScheduleTemplate.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleView)
            .WithTags("ScheduleTemplates")
            .WithName("GetScheduleTemplate")
            .Produces<ApiResult<GetScheduleTemplate.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get one schedule template with its (weekday × shift × role → count) lines.");
    }
}
