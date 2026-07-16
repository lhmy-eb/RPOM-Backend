using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.ListEInvoices;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class ListEInvoicesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoices",
                async (DateTime? fromDate, DateTime? toDate, string? search, string? status,
                    int pageNumber, int pageSize, ISender sender, CancellationToken ct) =>
                {
                    var query = new ListEInvoices.Query(
                        fromDate, toDate, search, status,
                        pageNumber < 1 ? 1 : pageNumber,
                        pageSize < 1 ? 50 : pageSize);
                    var result = await sender.Send(query, ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.EInvoiceView)
            .WithTags("EInvoice")
            .WithName("ListEInvoices")
            .Produces<ApiResult<Domain.Common.Page<ListEInvoices.Response>>>()
            .WithSummary("Danh sách hóa đơn điện tử (filter ngày / trạng thái / tìm kiếm)");
    }
}
