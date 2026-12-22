using System.Globalization;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises a year on its own (PlanYear, FiscalYr), which passes through: Safe Harbor keeps years. Every value must
/// be a four-digit year from 1900 to 2100, or the column fails closed. A year of birth is caught first by
/// <see cref="DateOfBirthDetector"/> (it outranks this type), since it can reveal an age over 89.
/// </summary>
public sealed class YearDetector() : SensitiveDataDetector(
    SensitiveDataType.Year,
    headerKeywords: ["year", "yr"])
{
    private const int EarliestYear = 1900;
    private const int LatestYear = 2100;

    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => AllValuesMatch(values, IsYear);

    /// <summary>Whether a value is a four-digit year from 1900 to 2100.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for a plain year.</returns>
    public static bool IsYear(string? value) =>
        value is not null
        && value.Trim().Length == 4
        && int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
        && year is >= EarliestYear and <= LatestYear;
}
