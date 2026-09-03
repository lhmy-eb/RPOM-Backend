using FluentAssertions;
using Rpom.Infrastructure.Ai.Chat.ReportTools;

namespace Rpom.Application.Tests.Ai;

public sealed class AssistantReportFilterResolverTests
{
    private static readonly FilterCandidate<int>[] Candidates =
    [
        new(1, "Q1", "Quầy chính"),
        new(2, "Q2", "Quầy phụ"),
    ];

    [Fact]
    public void ResolveUnique_PrefersAnExactCode()
    {
        AssistantFilterResolution<int> result =
            AssistantReportFilterResolver.ResolveUnique(null, " q1 ", Candidates, "counterSearch");

        result.Value.Should().Be(1);
        result.IsNoMatch.Should().BeFalse();
        result.Error.Should().BeNull();
    }

    [Fact]
    public void ResolveUnique_ReturnsBoundedAmbiguityInsteadOfPickingTheFirstNameMatch()
    {
        FilterCandidate<int>[] many = Enumerable.Range(1, 15)
            .Select(id => new FilterCandidate<int>(id, $"Q{id}", $"Quầy {id}"))
            .ToArray();

        AssistantFilterResolution<int> result =
            AssistantReportFilterResolver.ResolveUnique(null, "Quầy", many, "counterSearch");

        result.Value.Should().BeNull();
        result.Error!.Error.Should().Be("ambiguous_filter");
        result.Error.Candidates!.Value.GetArrayLength().Should().Be(10);
    }

    [Fact]
    public void ResolveUnique_CombinesExactIdAndTextWithoutSilentlyChangingTheId()
    {
        AssistantFilterResolution<int> result =
            AssistantReportFilterResolver.ResolveUnique(2, "Q1", Candidates, "counterSearch");

        result.Value.Should().BeNull();
        result.IsNoMatch.Should().BeTrue();
        result.Error.Should().BeNull();
    }

    [Fact]
    public void ResolveUnique_UsesTheExactIdToDisambiguateANameSearch()
    {
        AssistantFilterResolution<int> result =
            AssistantReportFilterResolver.ResolveUnique(2, "Quầy", Candidates, "counterSearch");

        result.Value.Should().Be(2);
        result.IsNoMatch.Should().BeFalse();
    }

    [Fact]
    public void ResolveUnique_ReportsANonMatchingSearchAsAnEmptyFilterResult()
    {
        AssistantFilterResolution<int> result =
            AssistantReportFilterResolver.ResolveUnique(null, "Không tồn tại", Candidates, "counterSearch");

        result.Value.Should().BeNull();
        result.IsNoMatch.Should().BeTrue();
        result.Error.Should().BeNull();
    }
}
