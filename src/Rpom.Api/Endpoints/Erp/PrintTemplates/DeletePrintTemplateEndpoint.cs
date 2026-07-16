using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.DeletePrintTemplate;

namespace Rpom.Api.Endpoints.Erp.PrintTemplates;

internal sealed class DeletePrintTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("api/erp/print-templates/{id:int}",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new DeletePrintTemplate.Command(id), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.PrintTemplateManage)
            .WithTags("PrintTemplates")
            .WithName("DeletePrintTemplate")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Delete a print template by ID.");
    }
}
