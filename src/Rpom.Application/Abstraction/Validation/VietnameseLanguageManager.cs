using System.Globalization;
using FluentValidation.Resources;

namespace Rpom.Application.Abstraction.Validation;

/// <summary>
///     Việt hoá message mặc định của FluentValidation.
///
///     Message của các validator built-in (<c>NotEmpty</c>, <c>MaximumLength</c>,
///     <c>InclusiveBetween</c>…) nằm trong resource tiếng Anh của thư viện, nên khi
///     một rule không có <c>.WithMessage(...)</c> riêng thì FE nhận đúng chuỗi
///     "'Code' must not be empty." và hiển thị y nguyên cho người dùng cuối.
///
///     Đăng ký ở <see cref="DependencyInjection.AddApplication" />: sửa một chỗ,
///     mọi validator trong Application đều nói tiếng Việt. Rule nào đã có
///     <c>.WithMessage(...)</c> thì message đó vẫn thắng — bảng này chỉ thay phần
///     mặc định.
///
///     Muốn tên field cũng ra tiếng Việt thì thêm <c>.WithName("Mã")</c> vào rule;
///     nếu không, <c>{PropertyName}</c> giữ tên property C# (FluentValidation tự
///     tách PascalCase, ví dụ "Base Uom Id").
/// </summary>
public sealed class VietnameseLanguageManager : LanguageManager
{
    public const string LanguageCode = "vi";

    public VietnameseLanguageManager()
    {
        // Chỉ định rõ culture: process chạy trong container với CurrentUICulture
        // là invariant/en-US, nên không thể trông vào culture của thread.
        Culture = new CultureInfo(LanguageCode);

        Add("NotNullValidator", "'{PropertyName}' không được để trống.");
        Add("NotEmptyValidator", "'{PropertyName}' không được để trống.");
        Add("NullValidator", "'{PropertyName}' phải để trống.");
        Add("EmptyValidator", "'{PropertyName}' phải để trống.");

        Add("MaximumLengthValidator", "'{PropertyName}' tối đa {MaxLength} ký tự (đang nhập {TotalLength}).");
        Add("MinimumLengthValidator", "'{PropertyName}' phải có ít nhất {MinLength} ký tự (đang nhập {TotalLength}).");
        Add("ExactLengthValidator", "'{PropertyName}' phải đúng {MaxLength} ký tự (đang nhập {TotalLength}).");
        Add("LengthValidator", "'{PropertyName}' phải từ {MinLength} đến {MaxLength} ký tự (đang nhập {TotalLength}).");

        Add("GreaterThanValidator", "'{PropertyName}' phải lớn hơn {ComparisonValue}.");
        Add("GreaterThanOrEqualValidator", "'{PropertyName}' phải lớn hơn hoặc bằng {ComparisonValue}.");
        Add("LessThanValidator", "'{PropertyName}' phải nhỏ hơn {ComparisonValue}.");
        Add("LessThanOrEqualValidator", "'{PropertyName}' phải nhỏ hơn hoặc bằng {ComparisonValue}.");
        Add("InclusiveBetweenValidator", "'{PropertyName}' phải từ {From} đến {To} (đang nhập {PropertyValue}).");
        Add("ExclusiveBetweenValidator", "'{PropertyName}' phải lớn hơn {From} và nhỏ hơn {To} (đang nhập {PropertyValue}).");

        Add("EqualValidator", "'{PropertyName}' phải bằng {ComparisonValue}.");
        Add("NotEqualValidator", "'{PropertyName}' không được bằng {ComparisonValue}.");

        Add("PredicateValidator", "'{PropertyName}' không hợp lệ.");
        Add("AsyncPredicateValidator", "'{PropertyName}' không hợp lệ.");
        Add("RegularExpressionValidator", "'{PropertyName}' sai định dạng.");
        Add("EmailValidator", "'{PropertyName}' không phải địa chỉ email hợp lệ.");
        Add("EnumValidator", "'{PropertyName}' không nhận giá trị '{PropertyValue}'.");
        Add("ScalePrecisionValidator",
            "'{PropertyName}' tối đa {ExpectedPrecision} chữ số, trong đó {ExpectedScale} chữ số thập phân "
            + "(đang nhập {Digits} chữ số và {ActualScale} chữ số thập phân).");
        Add("CreditCardValidator", "'{PropertyName}' không phải số thẻ hợp lệ.");
    }

    private void Add(string key, string message) => AddTranslation(LanguageCode, key, message);
}
