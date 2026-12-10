using System.Globalization;
using System.Text.RegularExpressions;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Dates about a person (birth, hire, service) keep their year, which HIPAA Safe Harbor allows, and get a new month and
/// day, always a real calendar date, written in the real value's format with any time of day kept. A value that isn't
/// a date gets a placeholder. Dates aren't keys, so many people may share one fake.
/// </summary>
/// <param name="category"><see cref="SensitiveDataType.Date"/> or <see cref="SensitiveDataType.DateOfBirth"/>.</param>
public sealed partial class DateFakeRule(SensitiveDataType category) : FakeRule(category, FakeRuleKind.Seeded)
{
    /// <summary>US date layouts, zero-padded ones first so a column written "02/04/1980" keeps its padding.</summary>
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy-M-d", "MM/dd/yyyy", "M/d/yyyy", "MM/dd/yy", "M/d/yy"];

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var match = DateAndRestPattern().Match(rawValue.Trim());
        if (!match.Success || !TryParseDate(match.Groups["date"].Value, out var realDate, out var format))
        {
            return FakeText.Placeholder(Category, random);
        }

        var month = 1 + random.Next(12);
        var day = 1 + random.Next(DateTime.DaysInMonth(realDate.Year, month));
        var fakeDate = new DateTime(realDate.Year, month, day, 0, 0, 0, DateTimeKind.Unspecified);

        // The time of day ("T08:15:00", " 00:00:00") is copied as it was.
        return fakeDate.ToString(format, CultureInfo.InvariantCulture) + match.Groups["rest"].Value;
    }

    /// <summary>Reads the date part with the first layout that fits it exactly.</summary>
    private static bool TryParseDate(string datePart, out DateTime date, out string format)
    {
        foreach (var candidateFormat in DateFormats)
        {
            if (DateTime.TryParseExact(datePart, candidateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                format = candidateFormat;
                return true;
            }
        }

        date = default;
        format = string.Empty;
        return false;
    }

    /// <summary>A date part, then optionally a space or "T" and anything after it (the time).</summary>
    [GeneratedRegex(@"^(?<date>\d{1,4}[-/]\d{1,2}[-/]\d{2,4})(?<rest>[ T].*)?$")]
    private static partial Regex DateAndRestPattern();
}
