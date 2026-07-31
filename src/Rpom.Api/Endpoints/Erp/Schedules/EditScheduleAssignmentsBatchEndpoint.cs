using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.EditScheduleAssignmentsBatch;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class EditScheduleAssignmentsBatchEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/schedules/{scheduleId:int}/assignments/batch",
                async (int scheduleId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<EditScheduleAssignmentsBatch.Response> result = await sender.Send(
                        new EditScheduleAssignmentsBatch.Command(
                            scheduleId,
                            request.Items.Select(i => new EditScheduleAssignmentsBatch.Item(
                                i.AssignmentId, i.StaffAccountId, i.ExpectedVersion)).ToList()), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("EditScheduleAssignmentsBatch")
            .Produces<ApiResult<EditScheduleAssignmentsBatch.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Apply many slot edits of ONE schedule in a single transaction (all-or-nothing). Each item "
                + "carries its own expectedVersion (409 if any is stale); constraint violations come back as "
                + "non-blocking per-item warnings computed across the whole batch.");
    }

    internal sealed record Request(IReadOnlyList<Item> Items);
    internal sealed record Item(int AssignmentId, int? StaffAccountId, int ExpectedVersion);
}
