using System.Globalization;
using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Birth years follow HIPAA Safe Harbor: a year that could mean an age of 90 or more becomes the latest such year (a
/// plain year a validator accepts, where the token says "1936 or earlier"); later years stay. Anything that isn't a
/// four-digit year becomes <c>**</c>.
/// </summary>
/// <param name="timeProvider">Clock for the cutoff, which moves with the calendar.</param>
public sealed class BirthYearFakeRule(TimeProvider timeProvider) : FakeRule(SensitiveDataType.BirthYear, FakeRuleKind.Computed)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var trimmed = rawValue.Trim();
        if (trimmed.Length != 4 || !int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var birthYear))
        {
            return "**";
        }

        // Someone born in (this year - 90) turns 90 this year, so that year and every earlier one may mean 90+.
        var latestGroupedYear = _timeProvider.GetUtcNow().Year - AgeRule.GroupedFromAge;
        return birthYear <= latestGroupedYear ? latestGroupedYear.ToString(CultureInfo.InvariantCulture) : trimmed;
    }
}
