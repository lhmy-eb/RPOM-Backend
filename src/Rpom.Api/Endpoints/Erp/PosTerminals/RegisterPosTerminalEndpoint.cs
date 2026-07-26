using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.PosTerminals.RegisterPosTerminal;

namespace Rpom.Api.Endpoints.Erp.PosTerminals;

internal sealed class RegisterPosTerminalEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/pos-terminals",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new RegisterPosTerminal.Command(request.Name), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.MasterDataManage)
            .Produces<ApiResult<RegisterPosTerminal.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithTags("PosTerminals")
            .WithName("RegisterPosTerminal")
            .WithSummary("Register a POS machine → return the DeviceToken (load it into the POS machine). "
                + "The machine is not bound to a counter; its counter is decided at runtime by the cashier's open drawer.");
    }

    internal sealed record Request(string Name);
}
