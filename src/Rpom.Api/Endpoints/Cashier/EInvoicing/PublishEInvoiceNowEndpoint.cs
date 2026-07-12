using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.PublishEInvoiceNow;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class PublishEInvoiceNowEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cashier/einvoice/{ticketId:long}/publish",
            async (long ticketId, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new PublishEInvoiceNow.Command(ticketId), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoicePublish)
            .Produces<ApiResult<PublishEInvoiceNow.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("EInvoice")
            .WithName("PublishEInvoiceNow")
            .WithSummary("Phát hành HĐĐT ngay (bỏ qua grace window / retry thủ công)");
    }
}
