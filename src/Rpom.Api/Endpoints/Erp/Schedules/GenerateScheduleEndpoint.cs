using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Schedules.GenerateSchedule;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Schedules;

internal sealed class GenerateScheduleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/schedules/generate",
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

                    Result<GenerateSchedule.Response> result =
                        await sender.Send(new GenerateSchedule.Command(request.TemplateId, week), ct);
                    return result.MatchCreated(u => $"/api/schedules/{u.Id}");
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Schedules")
            .WithName("GenerateSchedule")
            .Produces<ApiResult<GenerateSchedule.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Generate a week's DRAFT schedule from a template (greedy fill). Week must be a Monday ≥ next week.");
    }

    internal sealed record Request(int TemplateId, string WeekStartDate);
}
