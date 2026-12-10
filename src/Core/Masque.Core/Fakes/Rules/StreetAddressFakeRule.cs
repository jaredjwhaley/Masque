using System.Globalization;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Street addresses become a made-up house number, street name and suffix (<c>1482 Maple Ave</c>), in the real
/// value's case. No two real streets share a fake, so households stay apart.
/// </summary>
public sealed class StreetAddressFakeRule() : FakeRule(SensitiveDataType.StreetAddress, FakeRuleKind.Stored)
{
    /// <inheritdoc />
    public override string Normalize(string rawValue) => string.Join(' ', rawValue.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) => CreateStreet(random);

    /// <inheritdoc />
    public override string Reshape(string storedFake, string rawValue) => FakeText.MatchCase(storedFake, rawValue);

    /// <summary>A house number from 10 to 9999, a street name and a suffix.</summary>
    /// <param name="random">The random source.</param>
    /// <returns>The made-up street.</returns>
    internal static string CreateStreet(IRandomSource random) => string.Create(
        CultureInfo.InvariantCulture,
        $"{10 + random.Next(9990)} {FakeLists.Pick(FakeLists.StreetNames, random)} {FakeLists.Pick(FakeLists.StreetSuffixes, random)}");
}
