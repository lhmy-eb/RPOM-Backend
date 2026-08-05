using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Monitor.GetAiUsageStats;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class GetAiUsageStatsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/ai/monitor/stats",
                async (int? days, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetAiUsageStats.Query(days ?? 7), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiMonitor)
            .WithTags("AiMonitor")
            .WithName("GetAiUsageStats");
    }
}
