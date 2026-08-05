using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Lookups.GetCategories;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

internal sealed class GetCategoriesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/categories", async (ISender sender, CancellationToken ct) =>
            {
                Result<IReadOnlyList<GetCategories.CategoryItem>> result = await sender.Send(new GetCategories.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization()
            .WithTags("Lookups")
            .WithName("GetCategories")
            .Produces<ApiResult<IReadOnlyList<GetCategories.CategoryItem>>>()
            .WithSummary("List categories for selection lists.")
            .WithDescription("Request: none. Response: 200 OK — JSON array of GetCategories.CategoryItem.");
    }
}
