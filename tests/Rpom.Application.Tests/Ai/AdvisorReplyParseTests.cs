using FluentAssertions;
using Rpom.Domain.Ai;
using Rpom.Infrastructure.Ai;

namespace Rpom.Application.Tests.Ai;

/// <summary>
///     Pure JSON-parsing tests for <see cref="AdvisorReply.Parse" /> — no network, no DB. Covers the
///     hallucination guard (drop any itemId outside the OR's own candidate set) and the "anchor on
///     OR" default (an id the model never mentions stays kept; only an explicit keep:false drops it).
/// </summary>
public sealed class AdvisorReplyParseTests
{
    private static readonly IReadOnlySet<int> ValidIds = new HashSet<int> { 1, 2, 3 };

    [Fact]
    public void Parse_ValidJson_MapsAllFields()
    {
        // itemId 3 is deliberately NOT in the OR candidate set — it only shows up as an
        // LLM-added extra (e.g. a set-menu sibling the OR pipeline didn't consider).
        var validIds = new HashSet<int> { 1, 2 };
        const string json = """
            {
              "verdict": "MODIFY",
              "itemsToLock": [
                { "itemId": 1, "keep": true, "reason": "Còn nhiều thịt bò, giữ khoá." },
                { "itemId": 2, "keep": false, "reason": "Đặt bàn 19h cần món này." }
              ],
              "addedItems": [ { "itemId": 3, "reason": "Cũng dùng chung nguyên liệu khan hiếm." } ],
              "reasoning": "Đã kiểm tra getUpcomingReservations và getDishDetails.",
              "horizonUntil": "2026-08-02T06:00:00",
              "horizonBasis": "Theo ghi chú nhập hàng thứ 3 hàng tuần",
              "projectedGain": 250000
            }
            """;

        AdvisorReply? reply = AdvisorReply.Parse(json, validIds);

        reply.Should().NotBeNull();
        reply!.Verdict.Should().Be(LlmVerdict.Modify);
        reply.KeptItemIds.Should().BeEquivalentTo([1]); // 2 explicitly keep:false
        reply.AddedItemIds.Should().BeEquivalentTo([3]);
        reply.ItemReasons.Should().ContainKey(1).WhoseValue.Should().Contain("thịt bò");
        reply.ItemReasons.Should().ContainKey(2).WhoseValue.Should().Contain("Đặt bàn");
        reply.ItemReasons.Should().ContainKey(3).WhoseValue.Should().Contain("nguyên liệu");
        reply.Reasoning.Should().Contain("getUpcomingReservations");
        reply.ProjectedGain.Should().Be(250000m);
        reply.HorizonUntil.Should().Be(new DateTime(2026, 8, 2, 6, 0, 0));
        reply.HorizonBasis.Should().Be("Theo ghi chú nhập hàng thứ 3 hàng tuần");
    }

    [Fact]
    public void Parse_UnknownItemId_IsDropped()
    {
        const string json = """
            {
              "verdict": "ACCEPT",
              "itemsToLock": [
                { "itemId": 1, "keep": true },
                { "itemId": 999, "keep": false, "reason": "Món này không có trong đề xuất OR." }
              ],
              "addedItems": [],
              "reasoning": "OK."
            }
            """;

        AdvisorReply? reply = AdvisorReply.Parse(json, ValidIds);

        reply.Should().NotBeNull();
        // 999 is not an OR candidate — it must never appear anywhere, and dropping it must not
        // accidentally drop the real candidates (2 and 3 stay kept, defaulted, since unmentioned).
        reply!.KeptItemIds.Should().BeEquivalentTo([1, 2, 3]);
        reply.ItemReasons.Should().NotContainKey(999);
    }

    [Fact]
    public void Parse_MissingItem_DefaultsToKept()
    {
        // itemId 2 and 3 are OR candidates but never mentioned in itemsToLock at all.
        const string json = """
            {
              "verdict": "MODIFY",
              "itemsToLock": [ { "itemId": 1, "keep": false, "reason": "Gỡ khoá món này." } ],
              "addedItems": [],
              "reasoning": "Chỉ gỡ món 1, còn lại giữ nguyên theo OR."
            }
            """;

        AdvisorReply? reply = AdvisorReply.Parse(json, ValidIds);

        reply.Should().NotBeNull();
        reply!.KeptItemIds.Should().BeEquivalentTo([2, 3]); // 1 explicitly dropped; 2,3 default kept
    }

    [Fact]
    public void Parse_Garbage_ReturnsNull()
    {
        AdvisorReply.Parse("not json at all { broken", ValidIds).Should().BeNull();
        AdvisorReply.Parse("", ValidIds).Should().BeNull();
        AdvisorReply.Parse("""{ "verdict": "MAYBE" }""", ValidIds).Should().BeNull(); // unknown verdict
        AdvisorReply.Parse("""["not", "an", "object"]""", ValidIds).Should().BeNull();
    }

    [Fact]
    public void Parse_RejectVerdict_EmptyLockSet()
    {
        // Even if the model (incorrectly) still lists itemsToLock, REJECT means empty — never
        // silently keep a lock the model just explained why it doesn't believe in.
        const string json = """
            {
              "verdict": "REJECT",
              "itemsToLock": [ { "itemId": 1, "keep": true }, { "itemId": 2, "keep": true } ],
              "addedItems": [],
              "reasoning": "Tốc độ bán hôm nay bình thường so với baseline, đơn đột biến chỉ là catering."
            }
            """;

        AdvisorReply? reply = AdvisorReply.Parse(json, ValidIds);

        reply.Should().NotBeNull();
        reply!.Verdict.Should().Be(LlmVerdict.Reject);
        reply.KeptItemIds.Should().BeEmpty();
    }
}
