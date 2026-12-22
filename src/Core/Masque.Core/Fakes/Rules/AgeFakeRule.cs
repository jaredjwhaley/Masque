using System.Globalization;
using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Ages follow HIPAA Safe Harbor: up to 89 they stay, 90 and over become 90, a plain number a validator accepts (the
/// token's "90+" would fail a numeric check). Anything that isn't a whole number becomes <c>**</c>.
/// </summary>
public sealed class AgeFakeRule() : FakeRule(SensitiveDataType.Age, FakeRuleKind.Computed)
{
    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var trimmed = rawValue.Trim();
        if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var age))
        {
            return "**";
        }

        return age >= AgeRule.GroupedFromAge ? AgeRule.GroupedFromAge.ToString(CultureInfo.InvariantCulture) : trimmed;
    }
}
