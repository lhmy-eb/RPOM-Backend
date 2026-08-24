using System.Text.Json;
using FluentAssertions;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Application.Tests.Ai;

public sealed class AssistantToolsCatalogTests
{
    [Fact]
    public void Defs_RegistersFourteenUniqueTools_WithBoundedOperationalSchemas()
    {
        AssistantTools.Defs.Should().HaveCount(14);
        AssistantTools.Defs.Select(tool => tool.Function.Name).Should().OnlyHaveUniqueItems();

        string[] newTools = [
            "getTopOrderStaffByItem", "getTicketOperations", "getCartOperations",
            "getOrderItemOperations", "getPaymentOperations",
        ];
        AssistantTools.Defs.Select(tool => tool.Function.Name).Should().Contain(newTools);

        foreach (string name in newTools)
        {
            JsonElement schema = AssistantTools.Defs.Single(tool => tool.Function.Name == name).Function.Parameters;
            JsonElement properties = schema.GetProperty("properties");
            properties.TryGetProperty("fromDate", out _).Should().BeTrue();
            properties.TryGetProperty("toDate", out _).Should().BeTrue();
        }

        foreach (string name in newTools.Skip(1))
        {
            JsonElement limit = AssistantTools.Defs.Single(tool => tool.Function.Name == name)
                .Function.Parameters.GetProperty("properties").GetProperty("limit");
            limit.GetProperty("minimum").GetInt32().Should().Be(1);
            limit.GetProperty("maximum").GetInt32().Should().Be(200);
        }

        AssistantTools.Defs.Single(tool => tool.Function.Name == "analyzeItemPerformance").Function.Description
            .Should().Contain("TicketInvoiceLine");
        AssistantTools.Defs.Single(tool => tool.Function.Name == "getOrderItemOperations").Function.Description
            .Should().Contain("OrderItem");
    }
}
