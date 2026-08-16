using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.DiscountPolicies.ListDiscountPolicies;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

/// <summary>
/// Operational read-only endpoint: Cashier xem danh sách discount policy đang active
/// để áp dụng lên phiếu. Không cần master_data:view.
/// </summary>
internal sealed class ListDiscountPoliciesForCashierEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/discount-policies",
                async (string? search, bool? isActive, string? discountType, ISender sender, CancellationToken ct) =>
                {
                    // Luôn filter isActive=true cho cashier — chỉ xem policy đang active
                    Result<IReadOnlyList<ListDiscountPolicies.Response>> result =
                        await sender.Send(new ListDiscountPolicies.Query(search, isActive ?? true, discountType), ct);
                    return result.MatchOk();
                })
            // Reading the policy list is its own permission: a cashier can be allowed to see which
            // policies exist without being allowed to attach one to a ticket (ticket:apply_discount).
            .RequireAuthorization(Permissions.TicketDiscountPolicy)
            .WithTags("Tickets")
            .WithName("ListDiscountPoliciesForCashier")
            .Produces<ApiResult<IReadOnlyList<ListDiscountPolicies.Response>>>()
            .WithSummary("List active discount policies for cashier — operational read-only, no master_data:view needed.")
            .WithDescription("""
    Request: query search?:string, isActive?:bool (default true), discountType?:'TICKET_THRESHOLD'|'QUANTITY_ITEM'.
    Response: 200 OK — JSON array of ListDiscountPolicies.Response.
""");
    }
}
