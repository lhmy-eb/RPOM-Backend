using FluentAssertions;
using NSubstitute;
using Rpom.Application.Access;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Ai.Chat;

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
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentTurnResult(9, "ok", [])));

        var handler = new SendChatMessage.Handler(agent, currentStaff);
        var result = await handler.Handle(
            new SendChatMessage.Command(null, "Doanh thu hôm nay"),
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
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentTurnResult(9, "ok", [])));

        var handler = new SendChatMessage.Handler(agent, currentStaff);
        var result = await handler.Handle(
            new SendChatMessage.Command(null, "Doanh thu hôm nay"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        sourcePermissions.SetEquals([Permissions.AiAsk, Permissions.ReportRevenue]).Should().BeTrue();
    }
}
