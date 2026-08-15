using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Items.ListBomLines;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Kitchen;

/// <summary>
/// Operational read-only endpoint: Kitchen xem BOM (công thức) của item
/// để resolve nguyên liệu khi lock/unlock/return. Không cần master_data:view.
/// </summary>
internal sealed class ListBomLinesForKitchenEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/items/{itemId:int}/bom",
                async (int itemId, bool? isActive, ISender sender, CancellationToken ct) =>
                {
                    Result<IReadOnlyList<ListBomLines.Response>> result =
                        await sender.Send(new ListBomLines.Query(itemId, isActive), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .WithTags("Kitchen")
            .WithName("ListBomLinesForKitchen")
            .Produces<ApiResult<IReadOnlyList<ListBomLines.Response>>>()
            .WithSummary("List BOM lines for kitchen — operational read-only, no master_data:view needed.");
    }
}
