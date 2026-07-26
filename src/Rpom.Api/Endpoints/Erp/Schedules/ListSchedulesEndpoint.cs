using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.ListSchedules;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class ListSchedulesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/schedules",
                async ([FromQuery] string? fromWeek, [FromQuery] string? toWeek,
                    ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new ListSchedules.Query(ParseWeek(fromWeek), ParseWeek(toWeek)), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleView)
            .WithTags("Schedules")
            .WithName("ListSchedules")
            .Produces<ApiResult<IReadOnlyList<ListSchedules.Response>>>(StatusCodes.Status200OK)
            .WithSummary("List schedules (excludes scrapped). Optional fromWeek/toWeek filters as yyyy-MM-dd.");
    }

    private static DateOnly? ParseWeek(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d)
            ? d
            : null;
}
