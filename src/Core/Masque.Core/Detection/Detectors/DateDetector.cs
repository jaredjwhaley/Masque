using System.Text.RegularExpressions;

namespace Masque.Core.Detection;

/// <summary>Recognises dates tied to a person (hire, admission, service) by header words and value shape.</summary>
public sealed partial class DateDetector() : SensitiveDataDetector(
    SensitiveDataType.Date,
    headerKeywords: ["date", "dt"],
    valueShape: Shape(),
    shapeDescription: "dates")
{
    /// <summary>Whether a value has a date's shape (ISO or month/day/year, optionally with a time).</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for a date.</returns>
    public static bool IsDate(string? value) => !string.IsNullOrWhiteSpace(value) && Shape().IsMatch(value.Trim());

    [GeneratedRegex(@"^(\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}/\d{2,4})([ T]\d{1,2}:\d{2}(:\d{2})?.*)?$")]
    private static partial Regex Shape();
}
