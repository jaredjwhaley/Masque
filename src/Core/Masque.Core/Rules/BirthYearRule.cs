using System.Globalization;

namespace Masque.Core.Rules;

/// <summary>
/// Birth years follow HIPAA Safe Harbor: a year that could mean an age of 90 or more ("elements of dates, including
/// year, indicative of such age") is grouped as "<c>yyyy</c> or earlier"; later years stay as they are. Anything that
/// isn't a year becomes <c>**</c>. The cutoff moves with the calendar, so the rule reads the current year from a clock.
/// </summary>
/// <param name="timeProvider">The clock; <see cref="TimeProvider.System"/> outside tests.</param>
public sealed class BirthYearRule(TimeProvider timeProvider) : ITokenRule
{
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <inheritdoc />
    public SensitiveDataType Category => SensitiveDataType.BirthYear;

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

        if (normalized.Length != 4 || !int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var birthYear))
        {
            return "**";
        }

        // Someone born in (this year - 90) turns 90 this year, so that year and every earlier one may mean 90+.
        var latestGroupedYear = _timeProvider.GetUtcNow().Year - AgeRule.GroupedFromAge;
        return birthYear <= latestGroupedYear
            ? string.Create(CultureInfo.InvariantCulture, $"{latestGroupedYear} or earlier")
            : normalized;
    }
}
