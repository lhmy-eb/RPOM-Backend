using System.Globalization;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Resources;
using FluentValidation.Results;
using Rpom.Application.Abstraction.Validation;
using Rpom.Application.Uoms.CreateUom;

namespace Rpom.Application.Tests.Common;

/// <summary>
///     Message mặc định của FluentValidation đi thẳng ra FE qua
///     ValidationError.Errors[].Description, nên nó là text người dùng cuối đọc.
///     Các test này khoá lại việc nó phải là tiếng Việt.
/// </summary>
public class ValidationMessageLanguageTests
{
    private static IDisposable UseVietnamese()
    {
        ILanguageManager previous = ValidatorOptions.Global.LanguageManager;
        ValidatorOptions.Global.LanguageManager = new VietnameseLanguageManager();
        return new Restore(() => ValidatorOptions.Global.LanguageManager = previous);
    }

    [Fact]
    public void NotEmpty_ReportsVietnameseMessageWithVietnameseFieldName()
    {
        using IDisposable _ = UseVietnamese();

        ValidationResult result = new CreateUom.Validator().Validate(
            new CreateUom.Command("", "", null, true));

        result.Errors.Select(e => e.ErrorMessage)
            .Should().Contain("'Mã đơn vị' không được để trống.")
            .And.Contain("'Tên đơn vị' không được để trống.");
    }

    [Fact]
    public void MaximumLength_ReportsVietnameseMessage()
    {
        using IDisposable _ = UseVietnamese();

        ValidationResult result = new CreateUom.Validator().Validate(
            new CreateUom.Command(new string('x', 21), "Chai", null, true));

        result.Errors.Select(e => e.ErrorMessage)
            .Should().Contain("'Mã đơn vị' tối đa 20 ký tự (đang nhập 21).");
    }

    [Fact]
    public void LanguageManager_PinsItsOwnCulture_SoServerLocaleCannotChangeIt()
    {
        // Container chạy với CurrentUICulture là invariant; nếu LanguageManager
        // không tự ghim culture thì nó rơi về resource tiếng Anh.
        var manager = new VietnameseLanguageManager();
        CultureInfo previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        try
        {
            manager.Culture.Should().Be(new CultureInfo(VietnameseLanguageManager.LanguageCode));
            manager.GetString("NotEmptyValidator")
                .Should().Be("'{PropertyName}' không được để trống.");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private sealed class Restore(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
