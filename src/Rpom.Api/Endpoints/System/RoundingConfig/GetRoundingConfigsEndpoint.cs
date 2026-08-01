using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Configuration.GetRoundingConfigs;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.RoundingConfig;

internal sealed class GetRoundingConfigsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/rounding-configs",
                async (ISender sender, CancellationToken ct) =>
                {
                    Result<IReadOnlyList<GetRoundingConfigs.RoundingConfigItem>> result =
                        await sender.Send(new GetRoundingConfigs.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ConfigView)
            .WithTags("RoundingConfig")
            .WithName("GetRoundingConfigs")
            .Produces<ApiResult<IReadOnlyList<GetRoundingConfigs.RoundingConfigItem>>>()
            .WithSummary("List all rounding config keys.");
    }
}
