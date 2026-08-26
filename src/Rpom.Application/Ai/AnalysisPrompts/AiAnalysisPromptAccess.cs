using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Access;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.AnalysisPrompts;

public static class AiAnalysisPromptAccess
{
    public static readonly Error Forbidden = Error.Unauthorized(
        "AiAnalysisPrompt.Forbidden",
        "Chỉ Chủ nhà hàng hoặc Quản trị hệ thống được cấu hình prompt phân tích AI.");

    public static async Task<Result> EnsureAsync(
        IDbContext db,
        ICurrentStaff currentStaff,
        CancellationToken ct)
    {
        string? roleCode = await db.StaffAccounts
            .Where(x => x.Id == currentStaff.StaffAccountId)
            .Select(x => x.Role.Code)
            .SingleOrDefaultAsync(ct);

        return roleCode is Roles.Owner or Roles.AdminVendor
            ? Result.Success()
            : Result.Failure(Forbidden);
    }
}
