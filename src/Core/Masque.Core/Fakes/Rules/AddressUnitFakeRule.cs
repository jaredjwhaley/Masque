using System.Globalization;
using System.Text.RegularExpressions;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Units keep their word and layout and get a new number of up to the same number of digits: <c>Apt 4B</c> might
/// become <c>Apt 17C</c>, <c>#12</c> becomes <c>#305</c>. A unit without a number gets a placeholder.
/// </summary>
public sealed partial class AddressUnitFakeRule() : FakeRule(SensitiveDataType.AddressUnit, FakeRuleKind.Seeded)
{
    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var match = UnitPattern().Match(rawValue.Trim());
        if (!match.Success)
        {
            return FakeText.Placeholder(Category, random);
        }

        // Up to 3 digits, so "Suite 210" stays a plausible suite number and "#1" can still become "#87".
        var numberLength = Math.Min(match.Groups["number"].Length, 3);
        var largestNumber = (int)Math.Pow(10, Math.Max(numberLength, 2)) - 1;
        var number = (1 + random.Next(largestNumber)).ToString(CultureInfo.InvariantCulture);

        var letter = match.Groups["letter"].Value;
        var fakeLetter = letter.Length == 0 ? string.Empty : FakeText.MatchCase(((char)('A' + random.Next(26))).ToString(), letter);

        return $"{match.Groups["word"].Value}{number}{fakeLetter}";
    }

    /// <summary>A word and spacing ("Apt ", "Suite ", "#"), a number, and an optional letter.</summary>
    [GeneratedRegex(@"^(?<word>[^\d]*)(?<number>\d+)(?<letter>[A-Za-z]?)$")]
    private static partial Regex UnitPattern();
}
