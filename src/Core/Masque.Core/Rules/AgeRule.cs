using System.Globalization;

namespace Masque.Core.Rules;

/// <summary>
/// Ages follow the HIPAA Safe Harbor rule: up to 89 they stay as they are, 90 and over become <c>90+</c> (so the
/// oldest people, who are few, can't be singled out), and anything that isn't a whole number becomes <c>**</c>.
/// </summary>
public sealed class AgeRule : ITokenRule
{
    /// <summary>The youngest age Safe Harbor requires grouping.</summary>
    public const int GroupedFromAge = 90;

    /// <inheritdoc />
    public SensitiveDataType Category => SensitiveDataType.Age;

    /// <inheritdoc />
    public TokenRuleKind Kind => TokenRuleKind.Transform;

    /// <inheritdoc />
    public string Normalize(string rawValue)
    {
        ArgumentNullException.ThrowIfNull(rawValue);
        return rawValue.Trim();
    }

    /// <inheritdoc />
    public string CreateToken(string normalized, IRandomSource random, int attempt)
    {
        ArgumentNullException.ThrowIfNull(normalized);

        if (!int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var age))
        {
            return "**";
        }

        return age >= GroupedFromAge ? $"{GroupedFromAge}+" : age.ToString(CultureInfo.InvariantCulture);
    }
}
