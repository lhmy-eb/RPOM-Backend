using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Rpom.Api.Endpoints.Erp.Ai;
using Rpom.Application.Access;
using Rpom.Application.Ai.Chat;
using Rpom.Domain.Common;

namespace Rpom.Application.Tests.Ai;

public sealed class ChatRequestBodyLimitTests
{
    [Fact]
    public Task ChatEndpoint_MalformedJsonReturnsProblem400WithoutDispatch() =>
        AssertRejectedBindingAsync("{", "application/json", HttpStatusCode.BadRequest);

    [Fact]
    public Task ChatEndpoint_EmptyJsonBodyReturnsProblem400WithoutDispatch() =>
        AssertRejectedBindingAsync("", null, HttpStatusCode.BadRequest);

    [Fact]
    public Task ChatEndpoint_IncompatiblePropertyTypeReturnsProblem400WithoutDispatch() =>
        AssertRejectedBindingAsync(
            "{\"message\":{\"unexpected\":true}}",
            "application/json",
            HttpStatusCode.BadRequest);

    [Fact]
    public Task ChatEndpoint_WrongContentTypeReturnsProblem415WithoutDispatch() =>
        AssertRejectedBindingAsync(
            "{\"message\":\"hello\"}",
            "text/plain",
            HttpStatusCode.UnsupportedMediaType);

    [Fact]
    public async Task ChatEndpoint_AllowsCanonicalContextNear128kButRejectsOversizedWhitespaceAndEscapedBodies()
    {
        ISender sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<SendChatMessage.Command>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new SendChatMessage.Response(7, "ok", [])));

        await using WebApplication app = await StartAppAsync(sender);
        using var client = new HttpClient { BaseAddress = new Uri(ServerAddress(app)) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");

        string nearCanonicalLimit =
            "{\"message\":\"Phan tich\",\"reportContext\":{\"reportType\":\"REVENUE\","
            + "\"filters\":{},\"data\":{\"summary\":\""
            + new string('x', 127_000)
            + "\"}}}";
        using HttpResponseMessage accepted = await client.PostAsync(
            "/api/ai/chat",
            new StringContent(nearCanonicalLimit, Encoding.UTF8, "application/json"));

        accepted.StatusCode.Should().Be(
            HttpStatusCode.OK,
            await accepted.Content.ReadAsStringAsync());

        string whitespacePadded = nearCanonicalLimit
            + new string(' ', checked((int)SendChatMessageEndpoint.MaxRequestBodyBytes));
        using HttpResponseMessage whitespaceRejected = await PostExpectingEarlyRejectionAsync(
            client,
            whitespacePadded);

        whitespaceRejected.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        string escapedBody = "{\"message\":\"" + string.Concat(
            Enumerable.Repeat("\\u0061", checked((int)SendChatMessageEndpoint.MaxRequestBodyBytes / 6))) + "\"}";
        using HttpResponseMessage escapedRejected = await PostExpectingEarlyRejectionAsync(
            client,
            escapedBody);

        escapedRejected.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        await sender.Received(1).Send(
            Arg.Any<SendChatMessage.Command>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ChatEndpoint_AdvertisesTheSamePerRouteRequestBodyLimit()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(Substitute.For<ISender>());
        WebApplication app = builder.Build();
        new SendChatMessageEndpoint().MapEndpoint(app);

        RouteEndpoint route = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single();

        route.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize
            .Should().Be(SendChatMessageEndpoint.MaxRequestBodyBytes);
    }

    private static async Task<WebApplication> StartAppAsync(ISender sender)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(sender);
        builder.Services.AddAuthorization(options => options.AddPolicy(
            Permissions.AiAsk,
            policy => policy.RequireAuthenticatedUser()));
        builder.Services
            .AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });

        WebApplication app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        new SendChatMessageEndpoint().MapEndpoint(app);
        await app.StartAsync();
        return app;
    }

    private static async Task AssertRejectedBindingAsync(
        string body,
        string? contentType,
        HttpStatusCode expectedStatus)
    {
        ISender sender = Substitute.For<ISender>();
        await using WebApplication app = await StartAppAsync(sender);
        using var client = new HttpClient { BaseAddress = new Uri(ServerAddress(app)) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");

        using HttpContent content = contentType is null
            ? new ByteArrayContent([])
            : new StringContent(body, Encoding.UTF8, contentType);
        using HttpResponseMessage response = await client.PostAsync("/api/ai/chat", content);

        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        string responseBody = await response.Content.ReadAsStringAsync();
        responseBody.Should().NotContain("JsonException");
        responseBody.Should().NotContain("NotSupportedException");
        responseBody.Should().NotContain("InvalidOperationException");
        responseBody.Should().NotContain("byte position");
        ProblemDetails? problem = JsonSerializer.Deserialize<ProblemDetails>(
            responseBody,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        problem.Should().NotBeNull();
        problem!.Status.Should().Be((int)expectedStatus);
        problem.Detail.Should().BeNull();
        await sender.DidNotReceive().Send(
            Arg.Any<SendChatMessage.Command>(),
            Arg.Any<CancellationToken>());
    }

    private static Task<HttpResponseMessage> PostExpectingEarlyRejectionAsync(
        HttpClient client,
        string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/ai/chat")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.ExpectContinue = true;
        return client.SendAsync(request);
    }

    private static string ServerAddress(WebApplication app) => app.Services
        .GetRequiredService<IServer>()
        .Features
        .Get<IServerAddressesFeature>()!
        .Addresses
        .Single();

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
