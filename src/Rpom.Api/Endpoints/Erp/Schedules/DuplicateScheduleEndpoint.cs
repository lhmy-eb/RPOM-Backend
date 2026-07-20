using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.DuplicateSchedule;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class DuplicateScheduleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/schedules/duplicate",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    if (!DateOnly.TryParseExact(
                            request.WeekStartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out DateOnly week))
                    {
                        return Microsoft.AspNetCore.Http.Results.Problem(
                            title: "Schedule.WeekStartDateInvalid",
                            detail: "weekStartDate phải có dạng yyyy-MM-dd.",
                            statusCode: StatusCodes.Status400BadRequest);
                    }

                    Result<DuplicateSchedule.Response> result =
                        await sender.Send(new DuplicateSchedule.Command(request.SourceScheduleId, week), ct);
                    return result.MatchCreated(u => $"/api/schedules/{u.Id}");
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("DuplicateSchedule")
            .Produces<ApiResult<DuplicateSchedule.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Create a new week's DRAFT by copying an existing schedule's assignments (keeps staff, "
                + "shifts each slot to the same weekday). Week must be a Monday ≥ next week.");
    }

    internal sealed record Request(int SourceScheduleId, string WeekStartDate);
}
