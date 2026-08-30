using Rpom.Application.Common;

namespace Rpom.Application.Ai.LockSuggestions.Engine;

/// <summary>
///     DEFAULT horizon = the next 06:00 — the closed shift-cycle boundary (Ca Đêm ends 06:00),
///     i.e. the natural business-day edge and the conservative "next restock" assumption.
///     A CONTEXT horizon (Owner wrote the restock rhythm) is produced by the LLM advisor instead.
/// </summary>
public static class HorizonResolver
{
    public static DateTime DefaultUntil(DateTime now)
    {
        // 06:00 GIỜ VIỆT NAM — mốc kết thúc Ca Đêm, tức mép ngày nghiệp vụ. Lấy 06:00 UTC là rơi
        // vào 13:00 chiều giờ VN, sai hẳn ý nghĩa "tới lần nhập hàng kế tiếp".
        DateTime six = VietnamTime.ToUtc(VietnamTime.DateOf(now), new TimeOnly(6, 0));
        return now < six ? six : VietnamTime.ToUtc(VietnamTime.DateOf(now).AddDays(1), new TimeOnly(6, 0));
    }
}
