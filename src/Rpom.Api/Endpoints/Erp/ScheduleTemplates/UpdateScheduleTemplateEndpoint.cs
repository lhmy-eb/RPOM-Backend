using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.ScheduleTemplates.UpdateScheduleTemplate;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.ScheduleTemplates;

internal sealed class UpdateScheduleTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/schedule-templates/{id:int}",
                async (int id, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<UpdateScheduleTemplate.Response> result = await sender.Send(new UpdateScheduleTemplate.Command(
                        id, request.Name, request.Description, request.IsActive,
                        request.Lines.Select(l => new UpdateScheduleTemplate.Line(
                            l.DayOfWeek, l.ShiftId, l.RoleId, l.RequiredCount)).ToList()), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleTemplateManage)
            .WithTags("ScheduleTemplates")
            .WithName("UpdateScheduleTemplate")
            .Produces<ApiResult<UpdateScheduleTemplate.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Replace a schedule template's name/description/isActive and full line set.");
    }

    internal sealed record Request(string Name, string? Description, bool IsActive, IReadOnlyList<Line> Lines);
    internal sealed record Line(byte DayOfWeek, int ShiftId, int RoleId, int RequiredCount);
}
