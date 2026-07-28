using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Access.CreateRole;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Access;

internal sealed class CreateRoleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/access/roles",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<CreateRole.Response> result =
                        await sender.Send(new CreateRole.Command(request.Code, request.Name, request.Description), ct);
                    return result.MatchCreated(r => $"/api/access/roles/{r.Id}");
                })
            .RequireAuthorization(Permissions.StaffAccountManage)
            .WithTags("Access")
            .WithName("CreateRole")
            .Produces<ApiResult<CreateRole.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Create a custom (non-system) role.")
            .WithDescription("""
    Request: JSON body { code:string (UPPER_SNAKE), name:string, description?:string }.
    Code must be unique. Always created as a non-system role. Response: 201 Created.
""");
    }

    internal sealed record Request(string Code, string Name, string? Description);
}
