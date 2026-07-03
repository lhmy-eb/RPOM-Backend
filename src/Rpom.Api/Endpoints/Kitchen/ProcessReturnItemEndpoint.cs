using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.ProcessReturnItem;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class ProcessReturnItemEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/kitchen/order-items/{orderItemId:long}/process-return",
                async (long orderItemId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ProcessReturnItem.Command(
                        orderItemId,
                        request.RestockFull,
                        request.Note,
                        (request.Ingredients ?? []).Select(i => new ProcessReturnItem.IngredientReturn(i.ItemId, i.Quantity)).ToList(),
                        (request.Components ?? []).Select(c => new ProcessReturnItem.ComponentReturn(
                            c.OrderItemDetailId,
                            c.RestockFull,
                            (c.Ingredients ?? []).Select(i => new ProcessReturnItem.IngredientReturn(i.ItemId, i.Quantity)).ToList())).ToList()), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.OrderItemProcessReturn)
            .Produces<ApiResult<ProcessReturnItem.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("Kitchen")
            .WithName("ProcessReturnItem")
            .WithSummary("Kitchen processes a return line: full-by-BOM or per-ingredient restock. Set menu: send all this station's components; the set finishes only when every component is returned.");
    }

    /// <summary>
    ///     <c>RestockFull=true</c> → BE restocks by BOM × qty (Ingredients ignored). <c>false</c> → restock
    ///     exactly <c>Ingredients</c> (each item ≤ its BOM cap; empty = restock nothing). For a set menu,
    ///     leave the top-level Ingredients empty and submit <c>Components</c> (all of this station's at once).
    /// </summary>
    internal sealed record Request(
        bool RestockFull,
        string? Note,
        IReadOnlyList<IngredientRequest>? Ingredients,
        IReadOnlyList<ComponentRequest>? Components);

    internal sealed record IngredientRequest(int ItemId, decimal Quantity);

    internal sealed record ComponentRequest(
        int OrderItemDetailId, bool RestockFull, IReadOnlyList<IngredientRequest>? Ingredients);
}
