using FluentAssertions;
using FluentValidation;
using Rpom.Application.Common;

namespace Rpom.Application.Tests.Common;

public sealed class ContactValidationTests
{
    private sealed record Sample(string? Phone, string? Email, string? TaxCode = null, string? Cccd = null);

    private sealed class SampleValidator : AbstractValidator<Sample>
    {
        public SampleValidator()
        {
            RuleFor(x => x.Phone).PhoneFormat();
            RuleFor(x => x.Email).EmailFormat();
            RuleFor(x => x.TaxCode).TaxCodeFormat();
            RuleFor(x => x.Cccd).CccdFormat();
        }
    }

    private static readonly SampleValidator Validator = new();

    private static bool PhoneValid(string? phone) =>
        Validator.Validate(new Sample(phone, null)).Errors.All(e => e.PropertyName != nameof(Sample.Phone));

    private static bool EmailValid(string? email) =>
        Validator.Validate(new Sample(null, email)).Errors.All(e => e.PropertyName != nameof(Sample.Email));

    private static bool TaxCodeValid(string? taxCode) =>
        Validator.Validate(new Sample(null, null, TaxCode: taxCode)).Errors.All(e => e.PropertyName != nameof(Sample.TaxCode));

    private static bool CccdValid(string? cccd) =>
        Validator.Validate(new Sample(null, null, Cccd: cccd)).Errors.All(e => e.PropertyName != nameof(Sample.Cccd));

    [Theory]
    [InlineData("0912345678")]      // 10-digit mobile
    [InlineData("02838221234")]     // 11-digit landline
    [InlineData("+84912345678")]    // international
    [InlineData("  0912345678  ")]  // trimmed before match
    [InlineData(null)]              // optional → allowed
    [InlineData("")]                // optional → allowed
    public void PhoneFormat_Accepts_ValidOrEmpty(string? phone) => PhoneValid(phone).Should().BeTrue();

    [Theory]
    [InlineData("091234567")]       // too short
    [InlineData("1912345678")]      // must start 0 / +84
    [InlineData("09123456789012")]  // too long
    [InlineData("090-123-4567")]    // dashes not allowed
    [InlineData("abcdefghij")]      // letters
    public void PhoneFormat_Rejects_Invalid(string phone) => PhoneValid(phone).Should().BeFalse();

    [Theory]
    [InlineData("a@b.co")]
    [InlineData("long.name+tag@example.com")]
    [InlineData("  user@domain.vn  ")] // trimmed before match
    [InlineData(null)]
    [InlineData("")]
    public void EmailFormat_Accepts_ValidOrEmpty(string? email) => EmailValid(email).Should().BeTrue();

    [Theory]
    [InlineData("plainstring")]
    [InlineData("no@dot")]
    [InlineData("two@@at.com")]
    [InlineData("has space@x.com")]
    public void EmailFormat_Rejects_Invalid(string email) => EmailValid(email).Should().BeFalse();

    [Theory]
    [InlineData("0312345678")]      // 10-digit enterprise MST
    [InlineData("0312345678-001")]  // 10 + branch
    [InlineData("  0312345678  ")]  // trimmed before match
    [InlineData(null)]
    [InlineData("")]
    public void TaxCodeFormat_Accepts_ValidOrEmpty(string? taxCode) => TaxCodeValid(taxCode).Should().BeTrue();

    [Theory]
    [InlineData("123456789")]       // 9 digits — too short
    [InlineData("03123456789")]     // 11 digits
    [InlineData("0312345678-01")]   // branch must be 3 digits
    [InlineData("0312345678-0011")] // branch too long
    [InlineData("03123456AB")]      // letters
    public void TaxCodeFormat_Rejects_Invalid(string taxCode) => TaxCodeValid(taxCode).Should().BeFalse();

    [Theory]
    [InlineData("123456789012")]    // 12-digit CCCD
    [InlineData("123456789")]       // 9-digit legacy CMND
    [InlineData("  123456789012  ")] // trimmed before match
    [InlineData(null)]
    [InlineData("")]
    public void CccdFormat_Accepts_ValidOrEmpty(string? cccd) => CccdValid(cccd).Should().BeTrue();

    [Theory]
    [InlineData("12345678")]        // 8 digits
    [InlineData("1234567890")]      // 10 digits
    [InlineData("1234567890123")]   // 13 digits
    [InlineData("12345678901A")]    // letters
    public void CccdFormat_Rejects_Invalid(string cccd) => CccdValid(cccd).Should().BeFalse();
}
