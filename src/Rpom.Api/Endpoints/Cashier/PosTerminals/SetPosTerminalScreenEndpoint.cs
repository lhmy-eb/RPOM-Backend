using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.PosTerminals.SetPosTerminalScreen;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.PosTerminals;

internal sealed class SetPosTerminalScreenEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/pos-terminals/screen",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result result = await sender.Send(
                        new SetPosTerminalScreen.Command(request.IsOnTicketScreen), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.PaymentQr)
            .WithTags("PosTerminals")
            .WithName("SetPosTerminalScreen")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Cashier reports which screen (Ticket vs Floor Plan/Menu) its POS terminal is on — "
                + "gates whether the linked customer display shows a pending QR code. "
                + "Terminal identified via X-Terminal-Token header.");
    }

    internal sealed record Request(bool IsOnTicketScreen);
}
