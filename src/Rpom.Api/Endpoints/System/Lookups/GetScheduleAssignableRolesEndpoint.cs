using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Access.ListAssignableRoles;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

/// <summary>Read-only role lookup used by the Schedule assignment UI.</summary>
internal sealed class GetScheduleAssignableRolesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/schedule-roles", async (ISender sender, CancellationToken ct) =>
            {
                Result<ListAssignableRoles.Response> result =
                    await sender.Send(new ListAssignableRoles.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.ScheduleManage)
            .WithTags("Lookups")
            .WithName("GetScheduleAssignableRoles")
            .Produces<ApiResult<ListAssignableRoles.Response>>()
            .WithSummary("List assignable roles for schedule planning.");
    }
}
