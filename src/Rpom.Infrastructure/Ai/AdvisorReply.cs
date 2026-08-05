using System.Globalization;
using System.Text.Json;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Ai;

/// <summary>
///     Pure parse of the LLM's final JSON reply (spec §5 contract) into the fields
///     <c>LockSuggestionAdvisor</c> maps onto <c>AdvisorResult</c>. Extracted as a standalone,
///     network-free static so the hallucination guard and "missing item defaults to kept" logic
///     is unit-testable without spinning up any HTTP/DB infrastructure.
/// </summary>
public sealed record AdvisorReply(
    string Verdict,
    IReadOnlyList<int> KeptItemIds,
    IReadOnlyList<int> AddedItemIds,
    IReadOnlyDictionary<int, string> ItemReasons,
    string Reasoning,
    decimal? ProjectedGain,
    DateTime? HorizonUntil,
    string? HorizonBasis)
{
    /// <summary>
    ///     Parses the model's raw text into an <see cref="AdvisorReply" />, or null on malformed
    ///     JSON / an unrecognized verdict. <paramref name="validItemIds" /> is the OR's own
    ///     candidate set — <c>KeptItemIds</c> is computed as that set MINUS any id the model
    ///     explicitly marked <c>keep:false</c>: an id absent from <c>itemsToLock</c>, or present
    ///     with <c>keep:true</c>/omitted, defaults to KEPT (OR's numbers are ground truth — the
    ///     model can only veto, never silently drop). Any itemId not in <paramref name="validItemIds" />
    ///     is a hallucination and is dropped from <c>itemsToLock</c> handling entirely.
    /// </summary>
    public static AdvisorReply? Parse(string json, IReadOnlySet<int> validItemIds)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(StripCodeFence(json));
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (!root.TryGetProperty("verdict", out JsonElement verdictEl)
                || verdictEl.ValueKind != JsonValueKind.String) return null;
            string? verdict = verdictEl.GetString();
            if (verdict is not (LlmVerdict.Accept or LlmVerdict.Modify or LlmVerdict.Reject)) return null;

            string reasoning = root.TryGetProperty("reasoning", out JsonElement reasoningEl)
                                && reasoningEl.ValueKind == JsonValueKind.String
                ? reasoningEl.GetString() ?? ""
                : "";

            var reasons = new Dictionary<int, string>();
            var explicitlyDropped = new HashSet<int>();
            if (root.TryGetProperty("itemsToLock", out JsonElement itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in itemsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (!TryGetItemId(item, out int itemId)) continue;
                    if (!validItemIds.Contains(itemId)) continue; // hallucination guard

                    if (item.TryGetProperty("keep", out JsonElement keepEl) && keepEl.ValueKind == JsonValueKind.False)
                        explicitlyDropped.Add(itemId);

                    if (item.TryGetProperty("reason", out JsonElement reasonEl) && reasonEl.ValueKind == JsonValueKind.String)
                        reasons[itemId] = reasonEl.GetString() ?? "";
                }
            }

            // REJECT is an empty lock set regardless of what itemsToLock happened to contain.
            List<int> kept = verdict == LlmVerdict.Reject
                ? []
                : validItemIds.Except(explicitlyDropped).ToList();

            var added = new List<int>();
            if (root.TryGetProperty("addedItems", out JsonElement addedEl) && addedEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in addedEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (!TryGetItemId(item, out int itemId)) continue;
                    added.Add(itemId);
                    if (item.TryGetProperty("reason", out JsonElement reasonEl) && reasonEl.ValueKind == JsonValueKind.String)
                        reasons[itemId] = reasonEl.GetString() ?? "";
                }
            }

            decimal? projectedGain = root.TryGetProperty("projectedGain", out JsonElement gainEl)
                                      && gainEl.ValueKind == JsonValueKind.Number
                ? gainEl.GetDecimal()
                : null;

            // AdjustToUniversal is mandatory, not cosmetic: a bare DateTime.TryParse yields
            // Kind=Local or Unspecified, and Npgsql refuses to write anything but UTC into
            // `timestamp with time zone` — so the model answering with a horizon would blow up
            // the whole run at SaveChanges. Seen live on 2026-08-01.
            DateTime? horizonUntil = root.TryGetProperty("horizonUntil", out JsonElement horizonEl)
                                      && horizonEl.ValueKind == JsonValueKind.String
                                      && DateTime.TryParse(
                                          horizonEl.GetString(),
                                          CultureInfo.InvariantCulture,
                                          DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                                          out DateTime parsedHorizon)
                ? DateTime.SpecifyKind(parsedHorizon, DateTimeKind.Utc)
                : null;

            string? horizonBasis = root.TryGetProperty("horizonBasis", out JsonElement basisEl)
                                    && basisEl.ValueKind == JsonValueKind.String
                ? basisEl.GetString()
                : null;

            return new AdvisorReply(verdict, kept, added, reasons, reasoning, projectedGain, horizonUntil, horizonBasis);
        }
    }

    private static bool TryGetItemId(JsonElement item, out int itemId)
    {
        itemId = 0;
        return item.TryGetProperty("itemId", out JsonElement idEl)
               && idEl.ValueKind == JsonValueKind.Number
               && idEl.TryGetInt32(out itemId);
    }

    /// <summary>Models occasionally wrap JSON in ```json ... ``` despite instructions — strip it.</summary>
    private static string StripCodeFence(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return trimmed;

        int firstNewline = trimmed.IndexOf('\n');
        if (firstNewline < 0) return trimmed;
        int fenceEnd = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        if (fenceEnd <= firstNewline) return trimmed;

        return trimmed[(firstNewline + 1)..fenceEnd].Trim();
    }
}
