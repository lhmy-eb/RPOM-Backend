using Rpom.Domain.Common;

namespace Rpom.Domain.Menu;

public static class ChoiceCategoryErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "ChoiceCategory.NotFound",
        "Không tìm thấy Nhóm lựa chọn.");

    public static readonly Error NameDuplicate = Error.Conflict(
        "ChoiceCategory.NameDuplicate",
        "Tên Nhóm lựa chọn đã tồn tại.");

    public static readonly Error InUse = Error.Conflict(
        "ChoiceCategory.InUse",
        "Không xoá được vì Nhóm lựa chọn đang được Set menu sử dụng.");

    public static readonly Error ItemNotFound = Error.NotFound(
        "ChoiceCategory.ItemNotFound",
        "Có món trong danh sách không còn tồn tại. Hãy tải lại trang rồi chọn lại món.");

    public static readonly Error DuplicateModifierItem = Error.BadRequest(
        "ChoiceCategory.DuplicateModifierItem",
        "Một món đang bị thêm hai lần vào nhóm này. Hãy xoá bớt dòng trùng.");

    // Messages below are read by the restaurant owner in NextERP, so they use the labels shown
    // on screen (Món, Nhóm lựa chọn, Min, Max) rather than the database column names, name the
    // offending dish, and end with the action that fixes it.
    public static Error MaxPerModifierExceedsMaxChoice(
        string itemName, int maxPerModifier, int maxChoice) => Error.BadRequest(
        "Modifier.MaxPerModifierExceedsMaxChoice",
        $"Món “{itemName}” đang cho chọn tối đa {maxPerModifier}, nhiều hơn mức tối đa {maxChoice} " +
        $"của cả nhóm nên khách sẽ không bao giờ chọn được đủ. " +
        $"Hãy giảm Max của món xuống {maxChoice}, hoặc tăng Max của nhóm lựa chọn.");

    public static Error MinPerModifierExceedsMaxPerModifier(
        string itemName, int minPerModifier, int maxPerModifier) => Error.BadRequest(
        "Modifier.MinPerModifierExceedsMaxPerModifier",
        $"Món “{itemName}” có Min ({minPerModifier}) lớn hơn Max ({maxPerModifier}). " +
        "Hãy nhập Min nhỏ hơn hoặc bằng Max.");

    public static Error MinPerModifierSumExceedsMaxChoice(long sumMin, int maxChoice) => Error.BadRequest(
        "Modifier.MinPerModifierSumExceedsMaxChoice",
        $"Tổng Min của các món trong nhóm là {sumMin}, vượt mức tối đa {maxChoice} của cả nhóm " +
        "nên khách không thể chọn đủ số lượng bắt buộc. " +
        "Hãy giảm Min ở một vài món, hoặc tăng Max của nhóm lựa chọn.");

    public static Error MinChoiceUnreachable(long reachable, int minChoice) => Error.BadRequest(
        "ChoiceCategory.MinChoiceUnreachable",
        $"Nhóm lựa chọn bắt khách chọn tối thiểu {minChoice}, nhưng các món đang bật trong nhóm " +
        $"chỉ cho chọn tổng cộng {reachable} nên khách không bao giờ đặt được món này. " +
        "Hãy thêm món vào nhóm, tăng Max của món, hoặc giảm Min của nhóm lựa chọn.");
}
