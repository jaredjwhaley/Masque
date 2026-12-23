namespace Masque.Core.Detection;

/// <summary>
/// Recognises non-identifying codes (status, type, frequency) by header words. Codes pass through unmasked, so a code
/// vote only counts when the values back it up: each one shaped like a code, and the sample repeating itself the way
/// a short list of codes does. Anything else fails closed.
/// </summary>
public sealed class CodeDetector() : SensitiveDataDetector(
    SensitiveDataType.Code,
    headerKeywords:
    [
        "code", "status", "type", "frequency", "freq", "state", "gender", "sex", "flag", "category", "dept",
        "department", "language", "lang",
    ],
    // Diagnosis codes look like any code but are health data, a type of their own (DiagnosisCodeDetector).
    headerExclusions: ["diagnosis", "dx", "icd", "icd9", "icd10", "diag"])
{
    /// <summary>
    /// Headers of codes about the record itself: on/off flags and where a row came from, as
    /// <see cref="HeaderText.Normalize"/> writes them. Only these exact headers count. A general rule such as "starts
    /// with Is" would show health and other personal flags (IsPregnant, IsDisabled), so those stay masked.
    /// </summary>
    private static readonly HashSet<string> RecordCodeHeaders = new(StringComparer.Ordinal)
    {
        "active", "isactive", "deleted", "isdeleted", "enabled", "isenabled", "archived", "isarchived",
        "iscurrent", "isdefault", "isprocessed",
        "source", "datasource", "recordsource", "importsource", "sourcesystem",
    };

    private const int MaxCodeLength = 20;
    private const int MinDistinctCodesAllowed = 10;
    private const int MaxUnrepeatedCodeLength = 2;

    /// <inheritdoc />
    public override ColumnVote? CheckHeader(string header) =>
        header is not null && RecordCodeHeaders.Contains(HeaderText.Normalize(header))
            ? new ColumnVote(Type, VoteStrength.Strong, $"header \"{header}\" is a code about the record")
            : base.CheckHeader(header!);

    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => LooksLikeCode(values);

    /// <summary>
    /// True when a column's values can safely pass through as codes: every non-blank value passes
    /// <see cref="IsCodeValue"/>, at least one value repeats (unless every value is one or two characters), and there
    /// are few distinct values. Codes come from a short list, so they repeat; names and addresses mostly don't. A
    /// sample of longer values with no repeats, including a single row, fails closed and is masked.
    /// </summary>
    /// <param name="values">Sample values; blanks are ignored.</param>
    /// <returns>Whether the values can safely pass through as codes.</returns>
    public static bool LooksLikeCode(IEnumerable<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var nonBlank = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        if (nonBlank.Count == 0 || !nonBlank.All(IsCodeValue))
        {
            return false;
        }

        var distinct = nonBlank.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var someValueRepeats = distinct < nonBlank.Count;

        // One- and two-character values (A, T, FT, BW) are too short to identify anyone, so they don't need to repeat;
        // that keeps tiny samples of real codes readable. Anything longer must repeat to prove it comes from a list.
        var allVeryShort = nonBlank.All(value => value.Length <= MaxUnrepeatedCodeLength);
        if (!(someValueRepeats || allVeryShort) || distinct > Math.Max(MinDistinctCodesAllowed, nonBlank.Count / 5))
        {
            return false;
        }

        // First names repeat like codes do ("Type: Pat, Lee, Pat"), so a list where half or more of the different
        // values read as person names is refused: names must never pass through as codes.
        var distinctValues = nonBlank.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var personNameCount = distinctValues.Count(PersonNames.IsPersonName);
        return personNameCount * 2 < distinctValues.Count;
    }

    /// <summary>
    /// True when one value is shaped like a code: at most 20 characters, no email text, and no digits mixed with
    /// spaces (as in "123 Main St" or "Apt 4B"). Used on its own to re-check single values in a Code column.
    /// </summary>
    /// <param name="value">The value to check.</param>
    /// <returns>Whether the value may pass through as a code.</returns>
    public static bool IsCodeValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        var mixesDigitsAndSpaces = trimmed.Any(char.IsDigit) && trimmed.Any(char.IsWhiteSpace);
        return trimmed.Length <= MaxCodeLength && !trimmed.Contains('@') && !mixesDigitsAndSpaces;
    }
}
