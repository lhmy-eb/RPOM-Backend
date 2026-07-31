using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.AddScheduleAssignment;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class AddScheduleAssignmentEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/schedules/{scheduleId:int}/assignments",
                async (int scheduleId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    if (!DateOnly.TryParseExact(
                            request.WorkDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out DateOnly workDate))
                    {
                        return Microsoft.AspNetCore.Http.Results.Problem(
                            title: "Schedule.WorkDateInvalid",
                            detail: "workDate phải có dạng yyyy-MM-dd.",
                            statusCode: StatusCodes.Status400BadRequest);
                    }

                    Result<AddScheduleAssignment.Response> result = await sender.Send(
                        new AddScheduleAssignment.Command(
                            scheduleId, workDate, request.ShiftId, request.RoleId, request.StaffAccountId),
                        ct);
                    return result.MatchCreated(u => $"/api/schedules/assignments/{u.AssignmentId}");
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("AddScheduleAssignment")
            .Produces<ApiResult<AddScheduleAssignment.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary(
                "Add one assignment slot to a schedule (optionally pre-filled). "
                + "Template required-count is not a hard cap.");
    }

    internal sealed record Request(string WorkDate, int ShiftId, int RoleId, int? StaffAccountId);
}
