using Rpom.Domain.Common;

namespace Rpom.Domain.Ai;

public static class LockSuggestionErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "LockSuggestion.NotFound",
        "Không tìm thấy gợi ý khoá món.");

    public static readonly Error NotReady = Error.Conflict(
        "LockSuggestion.NotReady",
        "Gợi ý không ở trạng thái chờ duyệt.");

    public static readonly Error Expired = Error.Conflict(
        "LockSuggestion.Expired",
        "Gợi ý đã hết hạn (hết ca).");
}
