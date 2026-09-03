using System.Globalization;
using System.Text.Json;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

internal sealed class AssistantReportToolArguments(JsonElement root)
{
    public JsonElement Root { get; } = root;

    public static bool TryParse(
        string raw,
        out AssistantReportToolArguments? arguments,
        out AssistantReportToolPayloadResult? error)
    {
        try
        {
            JsonElement root = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw)
                .RootElement.Clone();
            if (root.ValueKind == JsonValueKind.Object)
            {
                arguments = new AssistantReportToolArguments(root);
                error = null;
                return true;
            }
        }
        catch (JsonException)
        {
            // Returned below as a stable validation error.
        }

        arguments = null;
        error = AssistantReportToolPayload.InvalidArguments(
            "validation.invalid_json", "arguments must be valid JSON");
        return false;
    }

    public bool TryRequiredDateRange(
        string fromName,
        string toName,
        out DateTime from,
        out DateTime to,
        out AssistantReportToolPayloadResult? error)
    {
        if (!TryDate(fromName, out DateTime? parsedFrom, out error)
            || !TryDate(toName, out DateTime? parsedTo, out error))
        {
            from = default;
            to = default;
            return false;
        }

        if (!parsedFrom.HasValue || !parsedTo.HasValue)
        {
            from = default;
            to = default;
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.required_date_range", $"{fromName} and {toName} are required");
            return false;
        }

        from = parsedFrom.Value;
        to = parsedTo.Value;
        if (from > to)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_range", $"{fromName} must be on or before {toName}");
            return false;
        }

        error = null;
        return true;
    }

    public bool TryOptionalDateRange(
        string fromName,
        string toName,
        out DateTime? from,
        out DateTime? to,
        out AssistantReportToolPayloadResult? error)
    {
        from = null;
        to = null;
        if (!TryDate(fromName, out DateTime? parsedFrom, out error))
        {
            return false;
        }

        if (!TryDate(toName, out DateTime? parsedTo, out error))
        {
            return false;
        }

        from = parsedFrom;
        to = parsedTo;

        if (from.HasValue != to.HasValue)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.incomplete_comparison_range",
                $"{fromName} and {toName} must be supplied together");
            return false;
        }

        if (from.HasValue && from > to)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_range", $"{fromName} must be on or before {toName}");
            return false;
        }

        return true;
    }

    public bool TryPositiveInt(
        string property,
        out int? value,
        out AssistantReportToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!Root.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetInt32(out int parsed) || parsed <= 0)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_arguments", $"{property} must be greater than 0", property);
            return false;
        }

        value = parsed;
        return true;
    }

    public bool TryPositiveLong(
        string property,
        out long? value,
        out AssistantReportToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!Root.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetInt64(out long parsed) || parsed <= 0)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_arguments", $"{property} must be greater than 0", property);
            return false;
        }

        value = parsed;
        return true;
    }

    public bool TryString(
        string property,
        out string? value,
        out AssistantReportToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!Root.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_arguments", $"{property} must be a string", property);
            return false;
        }

        value = string.IsNullOrWhiteSpace(element.GetString()) ? null : element.GetString()!.Trim();
        return true;
    }

    public bool TryPage(
        int defaultPageSize,
        int maximumPageSize,
        out int pageNumber,
        out int pageSize,
        out AssistantReportToolPayloadResult? error)
    {
        pageNumber = 1;
        pageSize = defaultPageSize;
        if (!TryBoundedInt("pageNumber", 1, 1, int.MaxValue, out pageNumber, out error))
        {
            return false;
        }

        return TryBoundedInt(
            "pageSize", defaultPageSize, 1, maximumPageSize, out pageSize, out error);
    }

    public bool TryBoundedInt(
        string property,
        int fallback,
        int minimum,
        int maximum,
        out int value,
        out AssistantReportToolPayloadResult? error)
    {
        value = fallback;
        error = null;
        if (!Root.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetInt32(out value) || value < minimum || value > maximum)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_range", $"{property} must be between {minimum} and {maximum}", property);
            return false;
        }

        return true;
    }

    public bool TryDecimal(
        string property,
        out decimal? value,
        out AssistantReportToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!Root.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetDecimal(out decimal parsed))
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_arguments", $"{property} must be a number", property);
            return false;
        }

        value = parsed;
        return true;
    }

    public bool TryBool(
        string property,
        bool fallback,
        out bool value,
        out AssistantReportToolPayloadResult? error)
    {
        value = fallback;
        error = null;
        if (!Root.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_arguments", $"{property} must be a boolean", property);
            return false;
        }

        value = element.GetBoolean();
        return true;
    }

    public bool TryEnum(
        string property,
        string fallback,
        IReadOnlyList<string> allowed,
        out string value,
        out AssistantReportToolPayloadResult? error)
    {
        value = fallback;
        if (!TryString(property, out string? candidate, out error))
        {
            return false;
        }

        if (candidate is null)
        {
            return true;
        }

        string? match = allowed.FirstOrDefault(option =>
            option.Equals(candidate, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_arguments",
                $"{property} must be one of: {string.Join(", ", allowed)}",
                property);
            return false;
        }

        value = match;
        return true;
    }

    private bool TryDate(
        string property,
        out DateTime? value,
        out AssistantReportToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!Root.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String
            || !DateTime.TryParseExact(
                element.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime parsed))
        {
            error = AssistantReportToolPayload.InvalidArguments(
                "validation.invalid_date", $"{property} must be an ISO date yyyy-MM-dd", property);
            return false;
        }

        value = parsed;
        return true;
    }
}
