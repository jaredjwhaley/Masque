namespace Masque.Core.Detection;

/// <summary>
/// Recognises dates of birth by header words; their values look like any other date. When every value is a plain
/// year, the column is a <see cref="BirthYearDetector"/> column instead, since Safe Harbor lets most years stay.
/// </summary>
public sealed class DateOfBirthDetector() : SensitiveDataDetector(
    SensitiveDataType.DateOfBirth,
    headerKeywords: ["dob", "birth", "bday"])
{
    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => !AllValuesMatch(values, YearDetector.IsYear);
}
