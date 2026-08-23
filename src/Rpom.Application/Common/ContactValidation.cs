using System.Text.RegularExpressions;
using FluentValidation;

namespace Rpom.Application.Common;

/// <summary>
///     Shared FluentValidation rule-builder extensions for user-supplied contact fields (phone,
///     email). Kept as rule-builder extensions — NOT a shared DTO/response — so every use-case
///     validator enforces the SAME format without copy-pasting a regex. Required-ness stays with
///     each use case (chain <c>.NotEmpty()</c>); these rules only check FORMAT and skip null/empty
///     so optional fields pass when omitted.
/// </summary>
public static partial class ContactValidation
{
    // Vietnamese phone: local "0" + 9–10 digits, or international "+84" + 9–10 digits.
    // No spaces/dashes — handlers only .Trim(), so the stored value stays canonical.
    [GeneratedRegex(@"^(0\d{9,10}|\+84\d{9,10})$")]
    private static partial Regex PhoneRegex();

    // Pragmatic email shape: one "@", a dot in the domain, no whitespace. Matches FluentValidation's
    // default intent without pulling in its net4x ASCII-only variant.
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();

    // Vietnamese tax code: 10 digits (enterprise), optionally + "-" + 3-digit branch (e.g. 0312345678-001).
    [GeneratedRegex(@"^\d{10}(-\d{3})?$")]
    private static partial Regex TaxCodeRegex();

    // Vietnamese citizen id: 12-digit CCCD, or legacy 9-digit CMND. No spaces/dashes.
    [GeneratedRegex(@"^(\d{9}|\d{12})$")]
    private static partial Regex CccdRegex();

    /// <summary>Phone format (skips null/empty). Add <c>.NotEmpty()</c> separately when required.</summary>
    public static IRuleBuilderOptions<T, string?> PhoneFormat<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(p => string.IsNullOrWhiteSpace(p) || PhoneRegex().IsMatch(p.Trim()))
            .WithMessage("Số điện thoại không đúng định dạng (VD: 0912345678 hoặc +84912345678).");

    /// <summary>Email format (skips null/empty). Add <c>.NotEmpty()</c> separately when required.</summary>
    public static IRuleBuilderOptions<T, string?> EmailFormat<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(e => string.IsNullOrWhiteSpace(e) || EmailRegex().IsMatch(e.Trim()))
            .WithMessage("{PropertyName} không đúng định dạng.");

    /// <summary>Tax-code (MST) format (skips null/empty). Add <c>.NotEmpty()</c> separately when required.</summary>
    public static IRuleBuilderOptions<T, string?> TaxCodeFormat<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(t => string.IsNullOrWhiteSpace(t) || TaxCodeRegex().IsMatch(t.Trim()))
            .WithMessage("Mã số thuế không đúng định dạng (10 số, hoặc 10 số-3 số chi nhánh).");

    /// <summary>CCCD/CMND format (skips null/empty). Add <c>.NotEmpty()</c> separately when required.</summary>
    public static IRuleBuilderOptions<T, string?> CccdFormat<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(c => string.IsNullOrWhiteSpace(c) || CccdRegex().IsMatch(c.Trim()))
            .WithMessage("CCCD/CMND không đúng định dạng (9 số CMND hoặc 12 số CCCD).");
}
