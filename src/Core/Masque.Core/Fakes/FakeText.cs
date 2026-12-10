using System.Text;
using Masque.Core.Rules;

namespace Masque.Core.Fakes;

/// <summary>Text helpers shared by the fake rules: copying a real value's layout onto a fake.</summary>
internal static class FakeText
{
    /// <summary>
    /// Writes the fake's digits into the real value's layout: every digit of the real value is replaced, in order, by
    /// the next digit of the fake, and everything else (dashes, spaces, brackets) stays. "(214) 867-5309" with fake
    /// digits 3125550142 becomes "(312) 555-0142".
    /// </summary>
    /// <param name="fakeDigits">The fake's digits.</param>
    /// <param name="rawValue">The real value whose layout to keep.</param>
    /// <returns>The laid-out fake, or <see langword="null"/> when the digit counts differ.</returns>
    public static string? ReshapeDigits(string fakeDigits, string rawValue)
    {
        if (TokenText.KeepDigits(rawValue).Length != fakeDigits.Length)
        {
            return null;
        }

        var builder = new StringBuilder(rawValue.Length);
        var nextDigit = 0;
        foreach (var character in rawValue.Trim())
        {
            builder.Append(char.IsAsciiDigit(character) ? fakeDigits[nextDigit++] : character);
        }

        return builder.ToString();
    }

    /// <summary>Gives the fake the real value's case when the real value is all capitals or all lowercase.</summary>
    /// <param name="fake">The fake, in its natural case.</param>
    /// <param name="rawValue">The real value.</param>
    /// <returns>The fake in matching case.</returns>
    public static string MatchCase(string fake, string rawValue)
    {
        var hasUpper = rawValue.Any(char.IsUpper);
        var hasLower = rawValue.Any(char.IsLower);

        return (hasUpper, hasLower) switch
        {
            (true, false) => fake.ToUpperInvariant(),
            (false, true) => fake.ToLowerInvariant(),
            _ => fake,
        };
    }

    /// <summary>A placeholder such as <c>[DATE-1A2B3C4D]</c>, for a value a rule can't fake realistically.</summary>
    /// <param name="category">The value's type.</param>
    /// <param name="random">The random source.</param>
    /// <returns>The placeholder.</returns>
    public static string Placeholder(SensitiveDataType category, IRandomSource random) =>
        $"[{category.ToString().ToUpperInvariant()}-{TokenText.RandomHex(random, 8)}]";
}
