using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// SSNs become <c>9xx-xx-xxxx</c>: the Social Security Administration never issues numbers starting with 9, so a fake
/// can't belong to a real person. Each spelling keeps its layout (<c>123456789</c> gets a fake without dashes).
/// </summary>
public sealed class SsnFakeRule() : FakeRule(SensitiveDataType.Ssn, FakeRuleKind.Stored)
{
    /// <inheritdoc />
    public override string Normalize(string rawValue) => TokenText.KeepDigits(rawValue);

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        $"9{TokenText.RandomDigits(random, 2)}-{TokenText.RandomDigits(random, 2)}-{TokenText.RandomDigits(random, 4)}";

    /// <inheritdoc />
    public override string Reshape(string storedFake, string rawValue) =>
        FakeText.ReshapeDigits(TokenText.KeepDigits(storedFake), rawValue) ?? storedFake;
}
