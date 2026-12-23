namespace Masque.Core.Detection;

/// <summary>
/// Decides whether a single value reads like a person's name, using the Census name lists. Shared by
/// <see cref="NameDetector"/> (to vote for names) and <see cref="CodeDetector"/> (to refuse names posing as codes).
/// </summary>
internal static class PersonNames
{
    /// <summary>Titles and credentials that may come before or after a name ("Dr. Pat Smith", "Lee Nguyen MD").</summary>
    private static readonly HashSet<string> TitlesAndCredentials = new(StringComparer.OrdinalIgnoreCase)
    {
        "dr", "mr", "mrs", "ms", "miss", "prof", "md", "do", "rn", "np", "pa", "dds", "phd", "jr", "sr", "ii", "iii", "iv",
    };

    /// <summary>
    /// True for "Pat", "Pat Smith", "Pat J. Smith", "Smith, Pat" and those with titles or credentials. A single word
    /// must be a first name that isn't also a city (Dallas, Austin), so place columns aren't taken for names; two or
    /// more words need a first name first and a known first name or surname last.
    /// </summary>
    /// <param name="value">One value.</param>
    /// <returns>Whether the value reads like a person's name.</returns>
    public static bool IsPersonName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        // "Smith, Pat" becomes "Pat Smith": the part after the comma is the given name.
        var text = value.Trim();
        var commaIndex = text.IndexOf(',', StringComparison.Ordinal);
        if (commaIndex > 0)
        {
            text = $"{text[(commaIndex + 1)..]} {text[..commaIndex]}";
        }

        // Words without titles, credentials or middle initials; periods are dropped so "Dr." matches "dr".
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(word => word.Trim('.'))
            .Where(word => word.Length > 1 && !TitlesAndCredentials.Contains(word))
            .ToList();

        if (words.Count == 0 || !words.All(IsNameWord))
        {
            return false;
        }

        if (words.Count == 1)
        {
            return ReferenceLists.FirstNames.Contains(words[0]) && !ReferenceLists.Cities.Contains(words[0]);
        }

        var last = words[^1];
        return ReferenceLists.FirstNames.Contains(words[0])
            && (ReferenceLists.Surnames.Contains(last) || ReferenceLists.FirstNames.Contains(last));
    }

    /// <summary>
    /// Whether text could be a name in any order: every word is a known first or last name. Looser than
    /// <see cref="IsPersonName"/>, for places where a wrong yes only costs a question.
    /// </summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> when it could be a person's name.</returns>
    public static bool MayBeName(string value)
    {
        if (IsPersonName(value))
        {
            return true;
        }

        var words = value.Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length > 1 && !TitlesAndCredentials.Contains(word))
            .ToList();
        return words.Count > 0 && words.All(word => ReferenceLists.Surnames.Contains(word) || ReferenceLists.FirstNames.Contains(word));
    }

    /// <summary>Letters, apostrophes and hyphens only (O'Neil, Smith-Jones).</summary>
    private static bool IsNameWord(string word) => word.All(c => char.IsLetter(c) || c is '\'' or '-');
}
