using System.Text.RegularExpressions;
using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// ZIP codes keep the 3-digit prefix HIPAA Safe Harbor allows and get new last digits (<c>75201</c> might become
/// <c>75238</c>), so they stay valid 5-digit codes in the same region. A small-population prefix becomes 000, as Safe
/// Harbor requires; a ZIP+4 gets a new extension. Anything that isn't a ZIP gets a placeholder.
/// </summary>
public sealed partial class ZipFakeRule() : FakeRule(SensitiveDataType.Zip, FakeRuleKind.Seeded)
{
    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var match = ZipPattern().Match(rawValue.Trim());
        if (!match.Success)
        {
            return FakeText.Placeholder(Category, random);
        }

        var prefix = match.Groups["prefix"].Value;
        var safePrefix = ZipRule.IsRestrictedPrefix(prefix) ? "000" : prefix;
        var extension = match.Groups["extension"].Success ? $"{match.Groups["separator"].Value}{TokenText.RandomDigits(random, 4)}" : string.Empty;

        return $"{safePrefix}{TokenText.RandomDigits(random, 2)}{extension}";
    }

    /// <summary>Five digits, optionally followed by a ZIP+4 extension.</summary>
    [GeneratedRegex(@"^(?<prefix>\d{3})\d{2}((?<separator>[- ]?)(?<extension>\d{4}))?$")]
    private static partial Regex ZipPattern();
}
