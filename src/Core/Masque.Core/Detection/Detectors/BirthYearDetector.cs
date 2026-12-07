namespace Masque.Core.Detection;

/// <summary>
/// Recognises a year of birth on its own (Birth Year, YOB): a birth header over values that are all plain years.
/// It outranks <see cref="YearDetector"/>, because a birth year can point to an age over 89, which Safe Harbor
/// requires grouped. A birth header over full dates is a <see cref="DateOfBirthDetector"/> column instead.
/// </summary>
public sealed class BirthYearDetector() : SensitiveDataDetector(
    SensitiveDataType.BirthYear,
    headerKeywords: ["birth", "dob", "bday", "yob", "birthyear", "birthyr"])
{
    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => AllValuesMatch(values, YearDetector.IsYear);
}
