using Masque.Core.Detection;
using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Names become other names from the Census lists, keeping the real value's shape: the word count, middle initials,
/// "Last, First" order and all-capitals or all-lowercase writing. A single word that is a known first name gets a first
/// name, any other single word a surname, so a FirstName column still holds first names. Spellings in either order
/// ("Pat Smith", "SMITH, PAT") share one fake. Names are built from a stored seed, so two people may share a fake
/// name, as real people do: a name isn't a key, and unique fakes ran out near 5,000 names.
/// </summary>
public sealed class NameFakeRule() : FakeRule(SensitiveDataType.Name, FakeRuleKind.Seeded)
{
    /// <summary>Separates the surname from the given names in "Last, First" order.</summary>
    private const char SurnameSeparator = ',';

    /// <inheritdoc />
    public override string Normalize(string rawValue) => string.Join(' ', ParseName(rawValue).Words).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var words = ParseName(rawValue).Words;
        string fakeName;
        do
        {
            fakeName = DrawName(words, random);
        }
        // Checked against every name token there could ever be, not the ones handed out so far: a check that depended
        // on today's vault could change a seeded fake tomorrow.
        while (NameRule.CouldBeToken(fakeName));

        return Reshape(fakeName, rawValue);
    }

    /// <summary>Draws a name with the same word count, in "First Middle Last" order.</summary>
    private static string DrawName(IReadOnlyList<string> words, IRandomSource random)
    {

        if (words.Count == 1)
        {
            var list = ReferenceLists.FirstNames.Contains(words[0]) ? FakeLists.FirstNames : FakeLists.Surnames;
            return FakeLists.Pick(list, random);
        }

        var fakeWords = new List<string> { FakeLists.Pick(FakeLists.FirstNames, random) };
        foreach (var middleWord in words.Skip(1).Take(words.Count - 2))
        {
            fakeWords.Add(IsInitial(middleWord) ? ((char)('A' + random.Next(26))).ToString() : FakeLists.Pick(FakeLists.FirstNames, random));
        }

        fakeWords.Add(FakeLists.Pick(FakeLists.Surnames, random));
        return string.Join(' ', fakeWords);
    }

    /// <inheritdoc />
    public override string Reshape(string storedFake, string rawValue)
    {
        var (rawWords, surnameFirst) = ParseName(rawValue);
        var fakeWords = storedFake.Split(' ');

        // An initial written with a period ("Q.") keeps it.
        for (var i = 1; i < fakeWords.Length - 1 && i < rawWords.Count - 1; i++)
        {
            if (rawWords[i].EndsWith('.') && IsInitial(fakeWords[i]))
            {
                fakeWords[i] += ".";
            }
        }

        var laidOut = surnameFirst && fakeWords.Length > 1
            ? $"{fakeWords[^1]}{SurnameSeparator} {string.Join(' ', fakeWords[..^1])}"
            : string.Join(' ', fakeWords);

        return FakeText.MatchCase(laidOut, rawValue);
    }

    /// <summary>
    /// Splits a name into words in "First Middle Last" order. "Smith, Pat Q" (surname first, marked by a comma) gives
    /// "Pat", "Q", "Smith".
    /// </summary>
    private static (IReadOnlyList<string> Words, bool SurnameFirst) ParseName(string rawValue)
    {
        var commaPosition = rawValue.IndexOf(SurnameSeparator, StringComparison.Ordinal);
        if (commaPosition < 0)
        {
            return (SplitWords(rawValue), false);
        }

        var surnameWords = SplitWords(rawValue[..commaPosition]);
        var givenWords = SplitWords(rawValue[(commaPosition + 1)..]);
        return ([.. givenWords, .. surnameWords], true);
    }

    private static List<string> SplitWords(string text) =>
        [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>A single letter, with or without a period: "Q" or "Q.".</summary>
    private static bool IsInitial(string word) => word.TrimEnd('.').Length == 1;
}
