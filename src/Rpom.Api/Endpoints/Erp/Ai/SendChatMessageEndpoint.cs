using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Access;
using Rpom.Application.Ai.Chat;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class SendChatMessageEndpoint : IEndpoint
{
    public sealed record Request(
        long? ConversationId,
        string Message,
        ReportAnalysisContext? ReportContext);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/ai/chat",
                async (Request req, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new SendChatMessage.Command(req.ConversationId, req.Message, req.ReportContext),
                        ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiAsk)
            .WithTags("Ai")
            .WithName("SendChatMessage");
    }
}
