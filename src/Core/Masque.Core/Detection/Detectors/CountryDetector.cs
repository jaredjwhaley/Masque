using System.Collections.Frozen;
using System.Globalization;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises country columns. Country passes through unmasked, so, as with <see cref="StateDetector"/>, every value
/// must be a known country; anything else fails closed. Values alone give a weak vote.
/// </summary>
public sealed class CountryDetector() : SensitiveDataDetector(
    SensitiveDataType.Country,
    headerKeywords: ["country", "nationality"])
{
    /// <summary>Common spellings the operating system's region list doesn't carry.</summary>
    private static readonly string[] ExtraCountryNames =
        ["USA", "U.S.", "U.S.A.", "United States of America", "UK", "U.K.", "Great Britain", "England", "Scotland", "Wales"];

    // A static readonly field is built once, the first time the class is used, and .NET guarantees that runs on one
    // thread only, so the set is safe to share across threads without a lock.
    private static readonly FrozenSet<string> CountryNames = BuildCountryNames();

    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) =>
        AllValuesMatch(values, IsCountry);

    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, IsCountry, "countries", VoteStrength.Weak);

    /// <summary>Whether a value is a country by English name or ISO 3166 two- or three-letter code.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for a known country.</returns>
    public static bool IsCountry(string? value) => value is not null && CountryNames.Contains(value.Trim());

    /// <summary>
    /// Builds the country list from the operating system's region data (every country a specific culture belongs to),
    /// so Masque carries no hand-kept list of some 250 countries. A country missing from that data fails closed.
    /// </summary>
    private static FrozenSet<string> BuildCountryNames()
    {
        var names = new HashSet<string>(ExtraCountryNames, StringComparer.OrdinalIgnoreCase);

        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            RegionInfo region;
            try
            {
                region = new RegionInfo(culture.Name);
            }
            catch (ArgumentException)
            {
                // A few cultures have no region of their own; skip them.
                continue;
            }

            names.Add(region.TwoLetterISORegionName);
            names.Add(region.ThreeLetterISORegionName);
            names.Add(region.EnglishName);
        }

        return names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}
