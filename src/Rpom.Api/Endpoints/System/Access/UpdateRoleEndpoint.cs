using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Access.UpdateRole;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Access;

internal sealed class UpdateRoleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/access/roles/{id:int}",
                async (int id, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<UpdateRole.Response> result =
                        await sender.Send(new UpdateRole.Command(id, request.Name, request.Description), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.StaffAccountManage)
            .WithTags("Access")
            .WithName("UpdateRole")
            .Produces<ApiResult<UpdateRole.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Rename / re-describe a custom role.")
            .WithDescription("""
    Request: route id (int); JSON body { name:string, description?:string }. System roles are
    rejected (409). Code is immutable. Response: 200 OK — JSON UpdateRole.Response.
""");
    }

    internal sealed record Request(string Name, string? Description);
}
