using System.Globalization;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises age columns by the header word "age", when every value is a whole number from 0 to 130. Ages are then
/// reduced by <see cref="Rules.AgeRule"/> (90 and over become "90+") rather than tokenized.
/// </summary>
public sealed class AgeDetector() : SensitiveDataDetector(
    SensitiveDataType.Age,
    headerKeywords: ["age"])
{
    private const int OldestAge = 130;

    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => AllValuesMatch(values, IsAge);

    private static bool IsAge(string value) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var age) && age <= OldestAge;
}
