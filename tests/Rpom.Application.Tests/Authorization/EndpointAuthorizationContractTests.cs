using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rpom.Api.Endpoints;
using Rpom.Api.Endpoints.Cashier.Tickets;
using Rpom.Api.Endpoints.Erp.Inventory;
using Rpom.Api.Endpoints.Erp.Items;
using Rpom.Api.Endpoints.System.Access;
using Rpom.Api.Endpoints.System.Lookups;
using Rpom.Api.Endpoints.System.Printing;
using Rpom.Application.Access;

namespace Rpom.Application.Tests.Authorization;

public sealed class EndpointAuthorizationContractTests
{
    [Theory]
    [InlineData("GetAnalysisPromptSettingsEndpoint", "GET", "api/erp/ai-analysis-prompts")]
    [InlineData("SaveAnalysisPromptEndpoint", "PUT", "api/erp/ai-analysis-prompts")]
    [InlineData("ListAnalysisPromptHistoryEndpoint", "GET", "api/erp/ai-analysis-prompts/history")]
    [InlineData("RestoreAnalysisPromptEndpoint", "POST", "api/erp/ai-analysis-prompts/{id:long}/restore")]
    public void AiAnalysisPromptEndpoints_ExposeAuthenticatedRoleGuardedRoute(
        string endpointName,
        string expectedVerb,
        string expectedPattern)
    {
        Type? endpointType = typeof(IEndpoint).Assembly.GetTypes()
            .SingleOrDefault(type => type.FullName ==
                $"Rpom.Api.Endpoints.Erp.Ai.AnalysisPrompts.{endpointName}");
        endpointType.Should().NotBeNull($"{endpointName} must expose the AI analysis prompt API");

        RouteEndpoint route = RouteFor((IEndpoint)Activator.CreateInstance(endpointType!)!);
        route.RoutePattern.RawText.Should().Be(expectedPattern);
        route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Should().ContainSingle(expectedVerb);

        IAuthorizeData authorization = route.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Should().ContainSingle().Subject;
        authorization.Policy.Should().BeNull("Owner/AdminVendor access is enforced by the CQRS DB guard");
    }

    [Theory]
    [InlineData(typeof(GetStockDashboardEndpoint), Permissions.InventoryView)]
    [InlineData(typeof(ListStockMovementsEndpoint), Permissions.InventoryView)]
    [InlineData(typeof(GetStockableItemsEndpoint), Permissions.InventoryView)]
    [InlineData(typeof(ListUomConversionsEndpoint), Permissions.InventoryView)]
    [InlineData(typeof(CreateStockMovementEndpoint), Permissions.InventoryManage)]
    public void InventoryEndpoints_UseOnlyInventoryPolicies(Type endpointType, string expected)
    {
        PolicyFor((IEndpoint)Activator.CreateInstance(endpointType)!).Should().Be(expected);
    }

    [Theory]
    [InlineData(typeof(RegisterPrintersEndpoint))]
    [InlineData(typeof(GetPrintJobsEndpoint))]
    [InlineData(typeof(GetPrintDataEndpoint))]
    [InlineData(typeof(UpdatePrintJobStatusEndpoint))]
    public void PrintServiceEndpoints_RequireOnlyServiceAccess(Type endpointType)
    {
        PolicyFor((IEndpoint)Activator.CreateInstance(endpointType)!)
            .Should().Be(Permissions.PrintServiceAccess);
    }

    [Theory]
    [InlineData(typeof(GetScheduleAssignableRolesEndpoint))]
    [InlineData(typeof(GetScheduleStaffCandidatesEndpoint))]
    public void ScheduleLookups_RequireScheduleManage(Type endpointType)
    {
        PolicyFor((IEndpoint)Activator.CreateInstance(endpointType)!)
            .Should().Be(Permissions.ScheduleManage);
    }

    [Theory]
    [InlineData(typeof(ListAssignableRolesEndpoint))]
    [InlineData(typeof(ListStaffAccountsEndpoint))]
    public void AccountAdministrationLookups_StillRequireStaffAccountManage(Type endpointType)
    {
        PolicyFor((IEndpoint)Activator.CreateInstance(endpointType)!)
            .Should().Be(Permissions.StaffAccountManage);
    }

    [Theory]
    [InlineData(typeof(SetTicketTablesEndpoint))]
    public void TicketTableOwnershipEndpoints_RequireTransferPermission(Type endpointType)
    {
        PolicyFor((IEndpoint)Activator.CreateInstance(endpointType)!)
            .Should().Be(Permissions.TicketTransfer);
    }

    private static string? PolicyFor(IEndpoint endpoint)
    {
        IAuthorizeData authorization = RouteFor(endpoint).Metadata
            .GetOrderedMetadata<IAuthorizeData>()
            .Should().ContainSingle().Subject;
        return authorization.Policy;
    }

    private static RouteEndpoint RouteFor(IEndpoint endpoint)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(Substitute.For<ISender>());
        WebApplication app = builder.Build();
        endpoint.MapEndpoint(app);

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .Single();
    }
}
