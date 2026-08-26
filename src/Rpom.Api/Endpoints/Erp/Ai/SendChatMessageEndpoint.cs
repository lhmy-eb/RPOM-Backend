using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Access;
using Rpom.Application.Ai.Chat;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class SendChatMessageEndpoint : IEndpoint
{
    internal const long MaxRequestBodyBytes = 256 * 1024;

    public sealed record Request(
        long? ConversationId,
        string Message,
        ReportAnalysisContext? ReportContext);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/ai/chat", HandleAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBodyBytes))
            .RequireAuthorization(Permissions.AiAsk)
            .WithTags("Ai")
            .WithName("SendChatMessage");
    }

    private static async Task<IResult> HandleAsync(
        HttpContext context,
        ISender sender,
        CancellationToken ct)
    {
        if (context.Request.ContentLength > MaxRequestBodyBytes)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        IHttpMaxRequestBodySizeFeature? sizeFeature =
            context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false })
        {
            sizeFeature.MaxRequestBodySize = MaxRequestBodyBytes;
        }

        if (context.Request.ContentLength is 0)
        {
            return BindingProblem(StatusCodes.Status400BadRequest);
        }

        if (!context.Request.HasJsonContentType())
        {
            return BindingProblem(StatusCodes.Status415UnsupportedMediaType);
        }

        Request? req;
        try
        {
            req = await context.Request.ReadFromJsonAsync<Request>(ct);
        }
        catch (BadHttpRequestException exception)
            when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (BadHttpRequestException exception)
            when (exception.StatusCode == StatusCodes.Status415UnsupportedMediaType)
        {
            return BindingProblem(StatusCodes.Status415UnsupportedMediaType);
        }
        catch (BadHttpRequestException exception)
            when (exception.StatusCode == StatusCodes.Status400BadRequest)
        {
            return BindingProblem(StatusCodes.Status400BadRequest);
        }
        catch (JsonException)
        {
            return BindingProblem(StatusCodes.Status400BadRequest);
        }
        catch (Exception exception)
            when (exception is NotSupportedException or InvalidOperationException)
        {
            return BindingProblem(StatusCodes.Status415UnsupportedMediaType);
        }

        if (req is null)
        {
            return BindingProblem(StatusCodes.Status400BadRequest);
        }

        var result = await sender.Send(
            new SendChatMessage.Command(req.ConversationId, req.Message, req.ReportContext),
            ct);
        return result.MatchOk();
    }

    private static IResult BindingProblem(int statusCode) =>
        TypedResults.Problem(statusCode: statusCode);
}
