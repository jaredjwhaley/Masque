using System.Collections.Frozen;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises US state and territory columns. State passes through unmasked (HIPAA Safe Harbor only removes units
/// smaller than a state), so the values must all back the header up: a "State" column of workflow states (Open, Closed)
/// is left to <see cref="CodeDetector"/>, and anything else fails closed. Values alone give a weak vote.
/// </summary>
public sealed class StateDetector() : SensitiveDataDetector(
    SensitiveDataType.State,
    headerKeywords: ["state", "province"],
    headerExclusions: ["estate", "statement", "stated"])
{
    /// <summary>USPS names and two-letter abbreviations: 50 states, DC, territories and military "states".</summary>
    private static readonly FrozenSet<string> StatesAndTerritories = new[]
    {
        "AL", "Alabama", "AK", "Alaska", "AZ", "Arizona", "AR", "Arkansas", "CA", "California", "CO", "Colorado",
        "CT", "Connecticut", "DE", "Delaware", "FL", "Florida", "GA", "Georgia", "HI", "Hawaii", "ID", "Idaho",
        "IL", "Illinois", "IN", "Indiana", "IA", "Iowa", "KS", "Kansas", "KY", "Kentucky", "LA", "Louisiana",
        "ME", "Maine", "MD", "Maryland", "MA", "Massachusetts", "MI", "Michigan", "MN", "Minnesota",
        "MS", "Mississippi", "MO", "Missouri", "MT", "Montana", "NE", "Nebraska", "NV", "Nevada",
        "NH", "New Hampshire", "NJ", "New Jersey", "NM", "New Mexico", "NY", "New York", "NC", "North Carolina",
        "ND", "North Dakota", "OH", "Ohio", "OK", "Oklahoma", "OR", "Oregon", "PA", "Pennsylvania",
        "RI", "Rhode Island", "SC", "South Carolina", "SD", "South Dakota", "TN", "Tennessee", "TX", "Texas",
        "UT", "Utah", "VT", "Vermont", "VA", "Virginia", "WA", "Washington", "WV", "West Virginia",
        "WI", "Wisconsin", "WY", "Wyoming", "DC", "District of Columbia",
        "PR", "Puerto Rico", "GU", "Guam", "VI", "Virgin Islands", "AS", "American Samoa",
        "MP", "Northern Mariana Islands", "AA", "AE", "AP",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) =>
        AllValuesMatch(values, IsStateOrTerritory);

    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, IsStateOrTerritory, "US states", VoteStrength.Weak);

    /// <summary>Whether a value is a US state, territory or military state, by name or abbreviation.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for a state or territory.</returns>
    public static bool IsStateOrTerritory(string? value) => value is not null && StatesAndTerritories.Contains(value.Trim());
}
