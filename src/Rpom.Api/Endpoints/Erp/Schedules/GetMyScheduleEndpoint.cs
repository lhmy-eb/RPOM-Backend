using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.GetMySchedule;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class GetMyScheduleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/schedules/mine",
                async ([FromQuery] string? weekStartDate, ISender sender, CancellationToken ct) =>
                {
                    DateOnly? week = DateOnly.TryParseExact(
                        weekStartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d)
                        ? d
                        : null;
                    var result = await sender.Send(new GetMySchedule.Query(week), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleViewOwn)
            .WithTags("Schedules")
            .WithName("GetMySchedule")
            .Produces<ApiResult<IReadOnlyList<GetMySchedule.Response>>>(StatusCodes.Status200OK)
            .WithSummary("Staff: own assignments from PUBLISHED schedules only. Optional weekStartDate=yyyy-MM-dd.");
    }
}
