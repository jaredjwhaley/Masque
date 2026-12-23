using System.Text.RegularExpressions;
using Masque.Core.Detection;
using Masque.Core.Query;

namespace Masque.Core.Tables;

/// <summary>
/// Guards against tables with no header row. Their "column names" are real values, and Masque shows column names
/// freely, so a first row that may be data is never displayed or saved. For files a person is asked
/// (<see cref="Config.FirstRowReviewer"/>); a database table with such names is refused.
/// </summary>
public static partial class HeaderRow
{
    /// <summary>
    /// Whether a file's first row may be data rather than column names. Errs towards yes: a wrong yes costs a person one
    /// question, a wrong no shows real values. True when any cell looks like personal data, a number, an ID, a name or a
    /// place, or appears again further down its own column, or when Masque recognizes none of the names.
    /// </summary>
    /// <param name="firstRow">The first row's cells, as written.</param>
    /// <param name="columnSamples">Values from the rows below, per column.</param>
    /// <returns><see langword="true"/> when a person should say what the row is.</returns>
    public static bool MayBeData(IReadOnlyList<string> firstRow, IReadOnlyList<IReadOnlyList<string?>> columnSamples)
    {
        ArgumentNullException.ThrowIfNull(firstRow);
        ArgumentNullException.ThrowIfNull(columnSamples);

        return !firstRow.Any(ColumnClassifier.Default.RecognizesHeader)
            || firstRow.Where((cell, column) => LooksLikeValue(cell)
                || (column < columnSamples.Count && RepeatsBelow(cell, columnSamples[column]))).Any();
    }

    /// <summary>The neutral names of a table without a header row: Column1, Column2 and so on.</summary>
    /// <param name="count">How many columns the table has.</param>
    /// <returns>One name per column.</returns>
    public static IReadOnlyList<string> PositionNames(int count) => [.. Enumerable.Range(1, count).Select(position => $"Column{position}")];

    /// <summary>Whether one first-row cell reads like a value.</summary>
    private static bool LooksLikeValue(string cell)
    {
        if (string.IsNullOrWhiteSpace(cell))
        {
            return false;
        }

        var text = cell.Trim();
        if (ColumnClassifier.Default.LooksLikeSensitiveValue(text) || IsNumberOrId(text) || StreetAddressDetector.IsStreetAddress(text))
        {
            return true;
        }

        // Some header words are also names or places ("Price", "ID" for Idaho), so a single word Masque knows as a header
        // is let through. Longer text gets no such pass: "Salt Lake City" holds a header word and is still a value.
        var isKnownHeaderWord = !text.Any(char.IsWhiteSpace) && ColumnClassifier.Default.RecognizesHeader(text);
        return !isKnownHeaderWord && (PersonNames.MayBeName(text) || ReferenceLists.Cities.Contains(text)
            || StateDetector.IsStateOrTerritory(text) || CountryDetector.IsCountry(text));
    }

    /// <summary>
    /// A number in any common form ("38.5", "$1,500.00", "(12)"), or a code that is mostly digits ("A1001"). Names such as
    /// "Address1" and the U.S. retirement plans "401k" and "403b" are neither.
    /// </summary>
    private static bool IsNumberOrId(string text)
    {
        var digits = text.Count(char.IsDigit);
        var letters = text.Count(char.IsLetter);
        return digits > 0
            && (letters == 0 || (digits >= 3 && digits >= letters && !RetirementPlan().IsMatch(text)));
    }

    /// <summary>Whether a cell appears again in the rows below it, which column names don't.</summary>
    private static bool RepeatsBelow(string cell, IReadOnlyList<string?> values) =>
        !string.IsNullOrWhiteSpace(cell)
        && values.Any(value => string.Equals(value?.Trim(), cell.Trim(), StringComparison.OrdinalIgnoreCase));

    // ^(?:401|403|457)   one of the plan numbers, then optional spaces or an opening bracket
    // [kb]\b             the plan letter on its own, as in "401k", "401(k)" and "457 b"
    [GeneratedRegex(@"^(?:401|403|457)[\s(]*[kb]\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RetirementPlan();

    /// <summary>Throws when any column name looks like personal data (an SSN, email, phone number or date).</summary>
    /// <param name="table">The table's name, for the message.</param>
    /// <param name="headers">The raw column names, before any renaming.</param>
    /// <exception cref="QueryRejectedException">The names look like a data row; the message doesn't repeat them.</exception>
    public static void EnsureLooksLikeHeaders(string table, IEnumerable<string?> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        if (headers.Any(ColumnClassifier.Default.LooksLikeSensitiveValue))
        {
            throw new QueryRejectedException(
                $"The first row of table {table} looks like data, not column names. Add a header row and try again.");
        }
    }
}
