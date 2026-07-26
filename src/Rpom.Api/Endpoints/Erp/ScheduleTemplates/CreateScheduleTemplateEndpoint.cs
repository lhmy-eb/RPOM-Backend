using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.ScheduleTemplates.CreateScheduleTemplate;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.ScheduleTemplates;

internal sealed class CreateScheduleTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/schedule-templates",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<CreateScheduleTemplate.Response> result = await sender.Send(new CreateScheduleTemplate.Command(
                        request.Name, request.Description,
                        request.Lines.Select(l => new CreateScheduleTemplate.Line(
                            l.DayOfWeek, l.ShiftId, l.RoleId, l.RequiredCount)).ToList()), ct);
                    return result.MatchCreated(u => $"/api/schedule-templates/{u.Id}");
                })
            .RequireAuthorization(Permissions.ScheduleTemplateManage)
            .WithTags("ScheduleTemplates")
            .WithName("CreateScheduleTemplate")
            .Produces<ApiResult<CreateScheduleTemplate.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Create a schedule template with its (weekday × shift × role → count) lines.");
    }

    internal sealed record Request(string Name, string? Description, IReadOnlyList<Line> Lines);
    internal sealed record Line(byte DayOfWeek, int ShiftId, int RoleId, int RequiredCount);
}
