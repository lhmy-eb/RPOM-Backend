using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Access.ListStaffAccounts;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

/// <summary>Read-only staff lookup used by the Schedule assignment UI.</summary>
internal sealed class GetScheduleStaffCandidatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/schedule-staff",
                async (int? roleId, string? search, ISender sender, CancellationToken ct) =>
                {
                    Result<Page<ListStaffAccounts.Row>> result = await sender.Send(
                        new ListStaffAccounts.Query(roleId, search, 1, 200), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Lookups")
            .WithName("GetScheduleStaffCandidates")
            .Produces<ApiResult<Page<ListStaffAccounts.Row>>>()
            .WithSummary("List staff candidates for schedule assignment.");
    }
}
