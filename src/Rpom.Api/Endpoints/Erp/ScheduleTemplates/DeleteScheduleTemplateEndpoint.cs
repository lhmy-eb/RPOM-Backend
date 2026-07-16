using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.ScheduleTemplates.DeleteScheduleTemplate;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.ScheduleTemplates;

internal sealed class DeleteScheduleTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("api/schedule-templates/{id:int}",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new DeleteScheduleTemplate.Command(id), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.ScheduleTemplateManage)
            .WithTags("ScheduleTemplates")
            .WithName("DeleteScheduleTemplate")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Soft-delete (deactivate) a schedule template. Blocked if wired to auto-generation.");
    }
}
