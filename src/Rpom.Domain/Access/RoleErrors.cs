using Rpom.Domain.Common;

namespace Rpom.Domain.Access;

public static class RoleErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "Role.NotFound",
        "Vai trò không tồn tại.");

    public static readonly Error CodeTaken = Error.Conflict(
        "Role.CodeTaken",
        "Mã vai trò đã tồn tại.");

    public static readonly Error SystemRoleImmutable = Error.Conflict(
        "Role.SystemRoleImmutable",
        "Vai trò hệ thống không được sửa hoặc xoá.");

    public static readonly Error InUse = Error.Conflict(
        "Role.InUse",
        "Vai trò đang được gán cho tài khoản — hãy chuyển tài khoản sang vai trò khác trước khi xoá.");
}
