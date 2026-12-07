namespace Masque.Core.Detection;

/// <summary>
/// Recognises city or town columns by header words, or (a weak vote) by values that are U.S. cities of 25,000 people
/// or more from the Census place list.
/// </summary>
public sealed class CityDetector() : SensitiveDataDetector(
    SensitiveDataType.City,
    headerKeywords: ["city", "town", "municipality"])
{
    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, value => ReferenceLists.Cities.Contains(value.Trim()), "U.S. cities", VoteStrength.Weak);
}
