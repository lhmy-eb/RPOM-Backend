using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Configuration.BatchUpdateRoundingConfigs;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.RoundingConfig;

internal sealed class BatchUpdateRoundingConfigsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("api/rounding-configs",
                async ([FromBody] Request body, ISender sender, CancellationToken ct) =>
                {
                    var changes = body.Changes
                        .Select(c => new BatchUpdateRoundingConfigs.Change(c.KeyCode, c.Digits))
                        .ToList();

                    Result<BatchUpdateRoundingConfigs.Response> result =
                        await sender.Send(new BatchUpdateRoundingConfigs.Command(changes), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.UpdateRoundingConfig)
            .WithTags("RoundingConfig")
            .WithName("BatchUpdateRoundingConfigs")
            .Produces<ApiResult<BatchUpdateRoundingConfigs.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Batch update rounding config digits.");
    }

    internal sealed record Request(IReadOnlyList<ChangeDto> Changes);

    internal sealed record ChangeDto(string KeyCode, short Digits);
}
