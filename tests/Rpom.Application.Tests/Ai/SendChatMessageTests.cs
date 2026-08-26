using System.Text.Json;
using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Access;
using Rpom.Application.Ai.Chat;
using Rpom.Domain.Common;

namespace Rpom.Application.Tests.Ai;

public sealed class SendChatMessageTests
{
    [Fact]
    public async Task Handle_PassesExactDefensiveCopyOfEffectivePermissions()
    {
        var agent = Substitute.For<IAgentService>();
        var currentStaff = Substitute.For<ICurrentStaff>();
        var sourcePermissions = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.AiAsk,
            Permissions.ReportRevenue,
        };
        currentStaff.StaffAccountId.Returns(7);
        currentStaff.GetPermissions().Returns(sourcePermissions);

        IReadOnlySet<string>? receivedPermissions = null;
        agent.RunAsync(
                7,
                Arg.Do<IReadOnlySet<string>>(permissions => receivedPermissions = permissions),
                null,
                "Doanh thu hôm nay",
                null,
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentTurnResult(9, "ok", [])));

        var handler = new SendChatMessage.Handler(agent, currentStaff);
        var result = await handler.Handle(
            new SendChatMessage.Command(null, "Doanh thu hôm nay", null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        receivedPermissions.Should().NotBeNull();
        receivedPermissions!.SetEquals([Permissions.AiAsk, Permissions.ReportRevenue]).Should().BeTrue();
        ReferenceEquals(receivedPermissions, sourcePermissions).Should().BeFalse();
    }

    [Fact]
    public async Task Handle_KeepsRequestPermissionsUnchanged_WhenAgentMutatesReceivedCopy()
    {
        var agent = Substitute.For<IAgentService>();
        var currentStaff = Substitute.For<ICurrentStaff>();
        var sourcePermissions = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.AiAsk,
            Permissions.ReportRevenue,
        };
        currentStaff.StaffAccountId.Returns(7);
        currentStaff.GetPermissions().Returns(sourcePermissions);
        agent.RunAsync(
                7,
                Arg.Do<IReadOnlySet<string>>(permissions => ((HashSet<string>)permissions).Clear()),
                null,
                "Doanh thu hôm nay",
                null,
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentTurnResult(9, "ok", [])));

        var handler = new SendChatMessage.Handler(agent, currentStaff);
        var result = await handler.Handle(
            new SendChatMessage.Command(null, "Doanh thu hôm nay", null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        sourcePermissions.SetEquals([Permissions.AiAsk, Permissions.ReportRevenue]).Should().BeTrue();
    }

    [Fact]
    public async Task Handle_PassesStructuredReportContextWithoutChangingItsJson()
    {
        var agent = Substitute.For<IAgentService>();
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(7);
        currentStaff.GetPermissions().Returns([]);
        var reportContext = new ReportAnalysisContext(
            "TOP_ORDER_STAFF_BY_ITEM",
            JsonSerializer.SerializeToElement(new { fromDate = "2026-08-01" }),
            42,
            JsonSerializer.SerializeToElement(new[] { new { itemId = 42, totalQuantity = 6 } }));
        ReportAnalysisContext? receivedContext = null;
        agent.RunAsync(
                7,
                Arg.Any<IReadOnlySet<string>>(),
                null,
                "Phân tích báo cáo",
                Arg.Do<ReportAnalysisContext?>(context => receivedContext = context),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentTurnResult(9, "ok", [])));

        var result = await new SendChatMessage.Handler(agent, currentStaff).Handle(
            new SendChatMessage.Command(null, "Phân tích báo cáo", reportContext),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        receivedContext.Should().BeSameAs(reportContext);
        receivedContext!.Filters.GetProperty("fromDate").GetString().Should().Be("2026-08-01");
        receivedContext.Data[0].GetProperty("itemId").GetInt32().Should().Be(42);
    }

    [Fact]
    public async Task Handle_MapsAgentRequestValidationToAValidationResult()
    {
        var agent = Substitute.For<IAgentService>();
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(7);
        currentStaff.GetPermissions().Returns([]);
        var validationError = Error.BadRequest(
            "ReportAnalysisContext.Invalid",
            "Report analysis context is invalid.");
        agent.RunAsync(
                7,
                Arg.Any<IReadOnlySet<string>>(),
                null,
                "Phân tích báo cáo",
                Arg.Any<ReportAnalysisContext>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromException<AgentTurnResult>(new AgentRequestException(validationError)));

        var result = await new SendChatMessage.Handler(agent, currentStaff).Handle(
            new SendChatMessage.Command(null, "Phân tích báo cáo", ReportContext()),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(validationError);
        result.Error.Type.Should().Be(ErrorType.Validation);
    }

    private static ReportAnalysisContext ReportContext() => new(
        "TOP_ORDER_STAFF_BY_ITEM",
        JsonSerializer.SerializeToElement(new { fromDate = "2026-08-01" }),
        42,
        JsonSerializer.SerializeToElement(new[] { new { itemId = 42 } }));
}
