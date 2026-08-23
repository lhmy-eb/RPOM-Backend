using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Reports;
using Rpom.Application.Reports.TopOrderStaffByItemReport;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Reports;

internal sealed class TopOrderStaffByItemReportEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/reports/items/top-order-staff",
                async (DateTime? fromDate, DateTime? toDate, int? counterId, int? areaId,
                    int? itemId, string? search, ISender sender, CancellationToken ct) =>
                {
                    var filter = new ReportFilter(fromDate, toDate, counterId, areaId, null, null);
                    Result<IReadOnlyList<TopOrderStaffByItemReport.Response>> result =
                        await sender.Send(new TopOrderStaffByItemReport.Query(filter, itemId, search), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ReportItemConsumption)
            .WithTags("Reports")
            .WithName("TopOrderStaffByItemReport")
            .Produces<ApiResult<IReadOnlyList<TopOrderStaffByItemReport.Response>>>()
            .WithSummary("Top three ordering staff members by net item quantity");
    }
}
