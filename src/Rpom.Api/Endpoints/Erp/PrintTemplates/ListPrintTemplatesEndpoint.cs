using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.ListPrintTemplates;

namespace Rpom.Api.Endpoints.Erp.PrintTemplates;

internal sealed class ListPrintTemplatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/erp/print-templates",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListPrintTemplates.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintTemplateManage)
            .WithTags("PrintTemplates")
            .WithName("ListPrintTemplates")
            .Produces<ApiResult<ListPrintTemplates.Response>>()
            .WithSummary("List all print templates.");
    }
}
