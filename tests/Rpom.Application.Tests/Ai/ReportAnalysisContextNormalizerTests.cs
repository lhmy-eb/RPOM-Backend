using System.Text.Json;
using FluentAssertions;
using Rpom.Application.Abstraction.Ai;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Application.Tests.Ai;

public sealed class ReportAnalysisContextNormalizerTests
{
    private const string ReportType = "TOP_ORDER_STAFF_BY_ITEM";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Normalize_WrapsAnExactArrayAndOwnsTheRequestJsonElements()
    {
        ReportAnalysisContext context;
        using (JsonDocument filters = JsonDocument.Parse("""{"fromDate":"2026-08-01"}"""))
        using (JsonDocument data = JsonDocument.Parse("""[{"itemId":1,"name":"Phở bò"}]"""))
        {
            context = new ReportAnalysisContext(ReportType, filters.RootElement, 1, data.RootElement);
        }

        Result<NormalizedReportAnalysisContext> result = new ReportAnalysisContextNormalizer().Normalize(context);

        result.IsSuccess.Should().BeTrue();
        result.Value.IsTruncated.Should().BeFalse();
        result.Value.TotalItems.Should().Be(1);
        result.Value.IncludedItems.Should().Be(1);
        using JsonDocument envelope = JsonDocument.Parse(result.Value.Json);
        JsonElement root = envelope.RootElement;
        root.ValueKind.Should().Be(JsonValueKind.Object);
        root.GetProperty("reportType").GetString().Should().Be(ReportType);
        root.GetProperty("filters").GetProperty("fromDate").GetString().Should().Be("2026-08-01");
        root.GetProperty("selectedItemId").GetInt32().Should().Be(1);
        root.GetProperty("isTruncated").GetBoolean().Should().BeFalse();
        root.GetProperty("totalItems").GetInt32().Should().Be(1);
        root.GetProperty("includedItems").GetInt32().Should().Be(1);
        JsonElement exactData = root.GetProperty("data");
        exactData.GetArrayLength().Should().Be(1);
        exactData[0].GetProperty("itemId").GetInt32().Should().Be(1);
        exactData[0].GetProperty("name").GetString().Should().Be("Phở bò");
        result.Value.Json.Length.Should().BeLessThanOrEqualTo(24_000);
    }

    [Fact]
    public void Normalize_IncludesTheLargestCompleteArrayPrefixThatFitsTheModelBudget()
    {
        JsonElement source = ParseElement(LargeArrayJson(500, 120));

        Result<NormalizedReportAnalysisContext> result = new ReportAnalysisContextNormalizer()
            .Normalize(Context(source));

        result.IsSuccess.Should().BeTrue();
        result.Value.IsTruncated.Should().BeTrue();
        result.Value.TotalItems.Should().Be(500);
        result.Value.IncludedItems.Should().BeLessThan(result.Value.TotalItems).And.BeGreaterThan(0);
        result.Value.Json.Length.Should().BeLessThanOrEqualTo(24_000);
        using JsonDocument envelope = JsonDocument.Parse(result.Value.Json);
        JsonElement[] included = envelope.RootElement.GetProperty("data").EnumerateArray().ToArray();
        included.Select(x => x.GetProperty("sequence").GetInt32())
            .Should().Equal(Enumerable.Range(1, result.Value.IncludedItems));

        JsonElement next = source[result.Value.IncludedItems];
        JsonElement oneTooMany = JsonSerializer.SerializeToElement(
            included.Append(next).Select(x => x.Clone()).ToArray(), WebJson);
        string oversizedEnvelope = SerializeEnvelope(
            Context(source), oneTooMany, true, 500, result.Value.IncludedItems + 1);
        oversizedEnvelope.Length.Should().BeGreaterThan(24_000);
    }

    [Fact]
    public void Normalize_RecursivelyBoundsObjectArraysWhilePreservingScalarSummaries()
    {
        var input = new
        {
            summary = new { title = "Đào tạo chéo", netQuantity = 500, hasRefunds = true },
            groups = Enumerable.Range(1, 80).Select(group => new
            {
                groupId = group,
                label = $"Món {group}",
                staff = Enumerable.Range(1, 5).Select(staff => new
                {
                    staffId = staff,
                    note = new string('x', 120),
                }),
            }),
        };
        JsonElement source = JsonSerializer.SerializeToElement(input, WebJson);

        Result<NormalizedReportAnalysisContext> result = new ReportAnalysisContextNormalizer()
            .Normalize(Context(source));

        result.IsSuccess.Should().BeTrue();
        result.Value.IsTruncated.Should().BeTrue();
        result.Value.TotalItems.Should().Be(480);
        result.Value.IncludedItems.Should().BeLessThan(480);
        result.Value.Json.Length.Should().BeLessThanOrEqualTo(24_000);
        using JsonDocument envelope = JsonDocument.Parse(result.Value.Json);
        JsonElement root = envelope.RootElement;
        root.GetProperty("isTruncated").GetBoolean().Should().BeTrue();
        root.GetProperty("totalItems").GetInt32().Should().Be(480);
        root.GetProperty("includedItems").GetInt32().Should().Be(result.Value.IncludedItems);
        JsonElement bounded = root.GetProperty("data");
        bounded.GetProperty("summary").GetProperty("title").GetString().Should().Be("Đào tạo chéo");
        bounded.GetProperty("summary").GetProperty("netQuantity").GetInt32().Should().Be(500);
        bounded.GetProperty("summary").GetProperty("hasRefunds").GetBoolean().Should().BeTrue();
        CountArrayItems(bounded).Should().Be(result.Value.IncludedItems);
    }

    [Fact]
    public void Normalize_AcceptsNestingAtTwelveAndRejectsNestingAtThirteen()
    {
        var normalizer = new ReportAnalysisContextNormalizer();

        Result<NormalizedReportAnalysisContext> atLimit = normalizer.Normalize(Context(ParseElement(NestedObjectJson(12))));
        Result<NormalizedReportAnalysisContext> overLimit = normalizer.Normalize(Context(ParseElement(NestedObjectJson(13))));

        atLimit.IsSuccess.Should().BeTrue();
        AssertStableValidationError(overLimit);
    }

    [Fact]
    public void Normalize_AcceptsARequestAt128000CharactersAndRejectsTheNextCharacter()
    {
        ReportAnalysisContext atLimit = ContextWithSerializedLength(128_000);
        ReportAnalysisContext overLimit = ContextWithSerializedLength(128_001);
        JsonSerializer.Serialize(atLimit, WebJson).Length.Should().Be(128_000);
        JsonSerializer.Serialize(overLimit, WebJson).Length.Should().Be(128_001);

        var normalizer = new ReportAnalysisContextNormalizer();
        Result<NormalizedReportAnalysisContext> accepted = normalizer.Normalize(atLimit);
        Result<NormalizedReportAnalysisContext> rejected = normalizer.Normalize(overLimit);

        accepted.IsSuccess.Should().BeTrue();
        accepted.Value.IsTruncated.Should().BeTrue();
        accepted.Value.TotalItems.Should().Be(1);
        accepted.Value.IncludedItems.Should().Be(0);
        accepted.Value.Json.Length.Should().BeLessThanOrEqualTo(24_000);
        AssertStableValidationError(rejected);
    }

    [Fact]
    public void Normalize_ReturnsTheSameStableValidationErrorForMalformedOrUnsupportedContexts()
    {
        var normalizer = new ReportAnalysisContextNormalizer();
        var invalidContexts = new[]
        {
            new ReportAnalysisContext("UNKNOWN", ParseElement("{}"), null, ParseElement("[]")),
            new ReportAnalysisContext(ReportType, ParseElement("[]"), null, ParseElement("[]")),
            new ReportAnalysisContext(ReportType, ParseElement("{}"), null, default),
            new ReportAnalysisContext(ReportType, ParseElement("{}"), null, ParseElement("42")),
        };

        Result<NormalizedReportAnalysisContext>[] results = invalidContexts.Select(normalizer.Normalize).ToArray();

        results.Should().OnlyContain(x => x.IsFailure);
        results.Select(x => x.Error.Code).Should().OnlyContain(x => x == "ReportAnalysisContext.Invalid");
        results.Select(x => x.Error.Type).Should().OnlyContain(x => x == ErrorType.Validation);
        results.Select(x => x.Error.Description).Should().OnlyContain(x => x == "Report analysis context is invalid.");
    }

    [Fact]
    public void Normalize_ReturnsValidationWhenUncuttableObjectFieldsExceedTheModelBudget()
    {
        JsonElement data = JsonSerializer.SerializeToElement(new
        {
            summary = new string('界', 20_000),
            rows = Enumerable.Range(1, 10).Select(x => new { id = x }),
        }, WebJson);
        ReportAnalysisContext context = Context(data);
        JsonSerializer.Serialize(context, WebJson).Length.Should().BeLessThanOrEqualTo(128_000);

        Result<NormalizedReportAnalysisContext> result = new ReportAnalysisContextNormalizer().Normalize(context);

        AssertStableValidationError(result);
    }

    [Fact]
    public void Normalize_DoesNotClaimAnUnchangedObjectWasTruncatedAtTheExactBudgetBoundary()
    {
        ReportAnalysisContext context = ContextWithEnvelopeLength(24_001);
        SerializeEnvelope(context, context.Data, false, 0, 0).Length.Should().Be(24_001);
        SerializeEnvelope(context, context.Data, true, 0, 0).Length.Should().Be(24_000);

        Result<NormalizedReportAnalysisContext> result = new ReportAnalysisContextNormalizer().Normalize(context);

        AssertStableValidationError(result);
    }

    private static void AssertStableValidationError(Result<NormalizedReportAnalysisContext> result)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ReportAnalysisContext.Invalid");
        result.Error.Description.Should().Be("Report analysis context is invalid.");
        result.Error.Type.Should().Be(ErrorType.Validation);
    }

    private static ReportAnalysisContext Context(JsonElement data) =>
        new(ReportType, ParseElement("{}"), 1, data);

    private static ReportAnalysisContext ContextWithSerializedLength(int targetLength)
    {
        ReportAnalysisContext empty = Context(ParseElement("""[{"note":""}]"""));
        int overhead = JsonSerializer.Serialize(empty, WebJson).Length;
        return Context(ParseElement($$"""[{"note":"{{new string('x', targetLength - overhead)}}"}]"""));
    }

    private static ReportAnalysisContext ContextWithEnvelopeLength(int targetLength)
    {
        ReportAnalysisContext empty = Context(ParseElement("""{"summary":""}"""));
        int overhead = SerializeEnvelope(empty, empty.Data, false, 0, 0).Length;
        return Context(ParseElement($$"""{"summary":"{{new string('x', targetLength - overhead)}}"}"""));
    }

    private static JsonElement ParseElement(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string LargeArrayJson(int count, int noteLength) =>
        JsonSerializer.Serialize(
            Enumerable.Range(1, count).Select(x => new { sequence = x, note = new string('x', noteLength) }),
            WebJson);

    private static string NestedObjectJson(int depth)
    {
        string json = "0";
        for (int level = 0; level < depth; level++)
        {
            json = $$"""{"level":{{json}}}""";
        }

        return json;
    }

    private static int CountArrayItems(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.GetArrayLength() + element.EnumerateArray().Sum(CountArrayItems),
        JsonValueKind.Object => element.EnumerateObject().Sum(property => CountArrayItems(property.Value)),
        _ => 0,
    };

    private static string SerializeEnvelope(
        ReportAnalysisContext context,
        JsonElement data,
        bool isTruncated,
        int totalItems,
        int includedItems) =>
        JsonSerializer.Serialize(new
        {
            context.ReportType,
            context.Filters,
            context.SelectedItemId,
            IsTruncated = isTruncated,
            TotalItems = totalItems,
            IncludedItems = includedItems,
            Data = data,
        }, WebJson);
}
