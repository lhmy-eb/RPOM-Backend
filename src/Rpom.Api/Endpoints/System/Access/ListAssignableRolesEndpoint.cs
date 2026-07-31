using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Access.ListAssignableRoles;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Access;

internal sealed class ListAssignableRolesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/access/roles/assignable", async (ISender sender, CancellationToken ct) =>
            {
                Result<ListAssignableRoles.Response> result =
                    await sender.Send(new ListAssignableRoles.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.StaffAccountManage)
            .WithTags("Access")
            .WithName("ListAssignableRoles")
            .Produces<ApiResult<ListAssignableRoles.Response>>()
            .WithSummary("List roles that may be assigned to a staff account (no MANAGER, no ADMIN_VENDOR).")
            .WithDescription("""
    Request: none. Response: 200 OK — { roles: [{ id, code, name, description }] } for active roles
    excluding the elevated MANAGER and ADMIN_VENDOR. Custom roles are included. Use GET
    /api/access/roles when you need every role (e.g. the account window's role tree).
""");
    }
}
