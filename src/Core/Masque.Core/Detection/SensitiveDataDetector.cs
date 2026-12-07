using System.Globalization;
using System.Text.RegularExpressions;

namespace Masque.Core.Detection;

/// <summary>
/// Base for detectors built from header keywords and an optional value shape, which covers most types. A subclass
/// only supplies its type, keywords and pattern, and overrides a member when its type needs more (money, codes).
/// </summary>
/// <remarks>
/// Header keywords of 5 or more letters match anywhere in the normalized header ("telephone" contains "phone");
/// shorter ones must be a whole word ("SSN", "Zip"), so "id" doesn't match inside "paid". An exclusion word cancels
/// the vote ("CompanyName" is not a person's name).
/// </remarks>
public abstract class SensitiveDataDetector : ISensitiveDataDetector
{
    /// <summary>Share of the sampled values that must match the value shape for it to count.</summary>
    public const double MatchThreshold = 0.9;

    private const int SubstringKeywordLength = 5;

    private readonly IReadOnlyList<string> _headerKeywords;
    private readonly IReadOnlyList<string> _headerExclusions;
    private readonly Regex? _valueShape;
    private readonly string _shapeDescription;
    private readonly bool _shapeFlagsSingleValues;

    /// <summary>Creates a detector.</summary>
    /// <param name="type">The type it recognises.</param>
    /// <param name="headerKeywords">Lowercase words that suggest the type in a header.</param>
    /// <param name="headerExclusions">Lowercase words that cancel a keyword match.</param>
    /// <param name="valueShape">Pattern a value of this type matches, or <see langword="null"/> for none.</param>
    /// <param name="shapeDescription">Plural description of the shape for vote reasons ("SSNs").</param>
    /// <param name="shapeFlagsSingleValues">
    /// Whether the shape is distinctive enough to flag one value on its own; false for common shapes such as ZIP+4.
    /// </param>
    protected SensitiveDataDetector(
        SensitiveDataType type,
        IReadOnlyList<string> headerKeywords,
        IReadOnlyList<string>? headerExclusions = null,
        Regex? valueShape = null,
        string? shapeDescription = null,
        bool shapeFlagsSingleValues = true)
    {
        ArgumentNullException.ThrowIfNull(headerKeywords);

        Type = type;
        _headerKeywords = headerKeywords;
        _headerExclusions = headerExclusions ?? [];
        _valueShape = valueShape;
        _shapeDescription = shapeDescription ?? $"{type} values";
        _shapeFlagsSingleValues = shapeFlagsSingleValues;
    }

    /// <inheritdoc />
    public SensitiveDataType Type { get; }

    /// <inheritdoc />
    public virtual ColumnVote? CheckHeader(string header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var normalized = HeaderText.Normalize(header);
        var words = HeaderText.Words(header);

        var matches = _headerKeywords.Any(keyword => Matches(keyword, normalized, words))
            && !_headerExclusions.Any(keyword => Matches(keyword, normalized, words));

        return matches ? new ColumnVote(Type, VoteStrength.Strong, $"header \"{header}\" suggests {Type}") : null;
    }

    /// <inheritdoc />
    public virtual ColumnVote? CheckValues(IReadOnlyList<string> values)
    {
        if (_valueShape is null)
        {
            return null;
        }

        return VoteIfShared(values, _valueShape, _shapeDescription, VoteStrength.Strong);
    }

    /// <inheritdoc />
    public virtual bool ValuesAllow(IReadOnlyList<string> values) => true;

    /// <inheritdoc />
    public virtual bool MatchesValue(string value) =>
        _shapeFlagsSingleValues && _valueShape is not null && value is not null && _valueShape.IsMatch(value.Trim());

    /// <summary>Returns a vote when at least <see cref="MatchThreshold"/> of the values match the pattern.</summary>
    /// <param name="values">Non-blank sample values.</param>
    /// <param name="pattern">The shape to test.</param>
    /// <param name="description">Plural description for the reason.</param>
    /// <param name="strength">The vote's strength.</param>
    /// <returns>The vote, or <see langword="null"/>.</returns>
    protected ColumnVote? VoteIfShared(IReadOnlyList<string> values, Regex pattern, string description, VoteStrength strength)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return VoteIfShared(values, pattern.IsMatch, description, strength);
    }

    /// <summary>Returns a vote when at least <see cref="MatchThreshold"/> of the values pass the test.</summary>
    /// <param name="values">Non-blank sample values.</param>
    /// <param name="isMatch">The test each value must pass, such as membership in a list of known values.</param>
    /// <param name="description">Plural description for the reason.</param>
    /// <param name="strength">The vote's strength.</param>
    /// <returns>The vote, or <see langword="null"/>.</returns>
    protected ColumnVote? VoteIfShared(IReadOnlyList<string> values, Func<string, bool> isMatch, string description, VoteStrength strength)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(isMatch);

        return SharedByEnough(values, isMatch, out var matchFraction)
            ? new ColumnVote(Type, strength, string.Create(CultureInfo.InvariantCulture, $"{matchFraction:P0} of sampled values look like {description}"))
            : null;
    }

    /// <summary>Whether at least <see cref="MatchThreshold"/> of the values pass the test.</summary>
    /// <param name="values">Non-blank sample values.</param>
    /// <param name="isMatch">The test each value must pass.</param>
    /// <param name="matchFraction">The share of values that passed, from 0 to 1.</param>
    /// <returns><see langword="true"/> when enough values pass; never for an empty list.</returns>
    protected static bool SharedByEnough(IReadOnlyList<string> values, Func<string, bool> isMatch, out double matchFraction)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(isMatch);

        matchFraction = values.Count == 0 ? 0 : (double)values.Count(isMatch) / values.Count;
        return values.Count > 0 && matchFraction >= MatchThreshold;
    }

    /// <summary>
    /// Whether every value passes the test. Pass-through types (state, country, year) use this rather than
    /// <see cref="MatchThreshold"/>: one stray value in a column shown raw would leak.
    /// </summary>
    /// <param name="values">Non-blank sample values.</param>
    /// <param name="isMatch">The test each value must pass.</param>
    /// <returns><see langword="true"/> when there are values and all pass.</returns>
    protected static bool AllValuesMatch(IReadOnlyList<string> values, Func<string, bool> isMatch)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(isMatch);
        return values.Count > 0 && values.All(isMatch);
    }

    /// <summary>Whether a header contains any of the keywords, by the same matching rules as the header keywords.</summary>
    /// <param name="header">The column header.</param>
    /// <param name="keywords">Lowercase keywords; five letters or more match inside words, shorter ones whole words only.</param>
    /// <returns><see langword="true"/> when any keyword matches.</returns>
    protected static bool HeaderContainsAny(string header, IReadOnlyList<string> keywords)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        var normalized = HeaderText.Normalize(header);
        var words = HeaderText.Words(header);
        return keywords.Any(keyword => Matches(keyword, normalized, words));
    }

    /// <summary>
    /// Long keywords match inside the header; short ones must be a whole word, or the whole header (so "BDay",
    /// which splits into "b" and "day", still matches "bday").
    /// </summary>
    private static bool Matches(string keyword, string normalized, IReadOnlyList<string> words) =>
        keyword.Length >= SubstringKeywordLength
            ? normalized.Contains(keyword, StringComparison.Ordinal)
            : words.Contains(keyword) || normalized == keyword;
}
