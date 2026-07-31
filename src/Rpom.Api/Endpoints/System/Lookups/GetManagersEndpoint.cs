using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Lookups.GetManagers;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

internal sealed class GetManagersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/managers", async (ISender sender, CancellationToken ct) =>
            {
                Result<IReadOnlyList<GetManagers.ManagerItem>> result =
                    await sender.Send(new GetManagers.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization()
            .WithTags("Lookups")
            .WithName("GetManagers")
            .Produces<ApiResult<IReadOnlyList<GetManagers.ManagerItem>>>()
            .WithSummary("List active manager-level accounts for the 'responsible manager' picker.")
            .WithDescription("""
    Request: none. Response: 200 OK — JSON array of { id, fullName, roleCode } for active,
    unlocked Owner/Manager accounts. Used to record WHO is accountable for a sensitive action
    (e.g. CancelTicket.managerStaffId); it does not grant or verify any elevated permission.
""");
    }
}
