namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Cities become another US city name from the Census list, in the real value's case. Many real cities may share one
/// fake; a city is not a key.
/// </summary>
public sealed class CityFakeRule() : FakeRule(SensitiveDataType.City, FakeRuleKind.Seeded)
{
    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        FakeText.MatchCase(FakeLists.Pick(FakeLists.Cities, random), rawValue);
}
