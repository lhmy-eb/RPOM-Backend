using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetPosSettings;

namespace Rpom.Api.Endpoints.Cashier.Printing;

internal sealed class GetPosSettingsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/pos-settings",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetPosSettings.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintConfigManage)
            .WithTags("Printing")
            .WithName("GetPosSettings")
            .Produces<ApiResult<GetPosSettings.Response>>(StatusCodes.Status200OK)
            .WithSummary("POS-facing config flags. Scoped so cashiers never read the full config table.");
    }
}
