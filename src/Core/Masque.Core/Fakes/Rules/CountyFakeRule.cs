namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Counties become a county name found in many states (Washington, Jefferson...), keeping the word "County" when the
/// real value has it, in the real value's case.
/// </summary>
public sealed class CountyFakeRule() : FakeRule(SensitiveDataType.County, FakeRuleKind.Seeded)
{
    private const string CountyWord = " County";

    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var hasCountyWord = rawValue.TrimEnd().EndsWith(CountyWord, StringComparison.OrdinalIgnoreCase);
        var name = FakeLists.Pick(FakeLists.CountyNames, random) + (hasCountyWord ? CountyWord : string.Empty);
        return FakeText.MatchCase(name, rawValue);
    }
}
