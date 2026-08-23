using FluentAssertions;
using FluentValidation;
using Rpom.Application.Common;

namespace Rpom.Application.Tests.Common;

public sealed class ContactValidationTests
{
    private sealed record Sample(string? Phone, string? Email);

    private sealed class SampleValidator : AbstractValidator<Sample>
    {
        public SampleValidator()
        {
            RuleFor(x => x.Phone).PhoneFormat();
            RuleFor(x => x.Email).EmailFormat();
        }
    }

    private static readonly SampleValidator Validator = new();

    private static bool PhoneValid(string? phone) =>
        Validator.Validate(new Sample(phone, null)).Errors.All(e => e.PropertyName != nameof(Sample.Phone));

    private static bool EmailValid(string? email) =>
        Validator.Validate(new Sample(null, email)).Errors.All(e => e.PropertyName != nameof(Sample.Email));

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
}
