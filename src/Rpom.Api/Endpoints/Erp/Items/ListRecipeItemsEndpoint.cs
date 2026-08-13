using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Items.ListRecipeItems;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Items;

internal sealed class ListRecipeItemsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/items/recipes",
                async (
                    bool? hasRecipe,
                    int? categoryId,
                    string? search,
                    bool? isActive,
                    int? pageNumber,
                    int? pageSize,
                    ISender sender,
                    CancellationToken ct) =>
                {
                    Result<Page<ListRecipeItems.Item>> result = await sender.Send(new ListRecipeItems.Query(
                        hasRecipe ?? true, categoryId, search, isActive, pageNumber ?? 1, pageSize ?? 50), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.MasterDataView)
            .WithTags("Items")
            .WithName("ListRecipeItems")
            .Produces<ApiResult<Page<ListRecipeItems.Item>>>()
            .WithSummary("List items for the recipe window, split by recipe flag.")
            .WithDescription("""
    Request: query hasRecipe?:bool=true, categoryId?:int, search?:string, isActive?:bool,
    pageNumber?:int=1, pageSize?:int=50.
    hasRecipe=true returns dishes that already have a recipe, with BOM line counts.
    hasRecipe=false returns only items eligible to become one (not stock-tracked and not
    already used as a material in someone else's recipe).
    Response: 200 OK — JSON Page<ListRecipeItems.Item>.
""");
    }
}
