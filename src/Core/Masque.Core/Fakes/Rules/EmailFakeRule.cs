using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Emails become <c>first.last@example.invalid</c> from the Census name lists. The <c>.invalid</c> top-level domain is
/// reserved (RFC 2606) and never resolves, so nothing can be delivered. After repeated collisions digits are added.
/// </summary>
public sealed class EmailFakeRule() : FakeRule(SensitiveDataType.Email, FakeRuleKind.Stored)
{
    /// <summary>Attempts before digits are added to the local part.</summary>
    private const int PlainAddressAttempts = 10;

    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToLowerInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var localPart = $"{LettersOnly(FakeLists.Pick(FakeLists.FirstNames, random))}.{LettersOnly(FakeLists.Pick(FakeLists.Surnames, random))}";
        var suffix = attempt < PlainAddressAttempts ? string.Empty : TokenText.RandomDigits(random, 4);
        return $"{localPart}{suffix}@example.invalid";
    }

    /// <summary>Lowercase letters only, so names like O'Brien still make a valid address.</summary>
    private static string LettersOnly(string name) => new([.. name.ToLowerInvariant().Where(char.IsAsciiLetterLower)]);
}
