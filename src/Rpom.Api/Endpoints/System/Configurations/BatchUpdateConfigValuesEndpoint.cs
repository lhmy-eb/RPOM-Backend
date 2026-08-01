using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Configuration.BatchUpdateConfigValues;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Configurations;

internal sealed class BatchUpdateConfigValuesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("api/configs",
                async ([FromBody] Request body, ISender sender, CancellationToken ct) =>
                {
                    var changes = body.Changes
                        .Select(c => new BatchUpdateConfigValues.Change(c.Code, c.Value))
                        .ToList();

                    Result<BatchUpdateConfigValues.Response> result =
                        await sender.Send(new BatchUpdateConfigValues.Command(changes), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ConfigManage)
            .WithTags("Configurations")
            .WithName("BatchUpdateConfigValues")
            .Produces<ApiResult<BatchUpdateConfigValues.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Batch update config values (only changed fields).")
            .WithDescription(
                "Request: JSON body { changes: [{ code, value }] }. Response: 200 OK — updated items.");
    }

    internal sealed record Request(IReadOnlyList<ChangeDto> Changes);

    internal sealed record ChangeDto(string Code, string? Value);
}
