namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Special-category values (race, ethnicity, religion and the like) become a neutral answer such as "Not specified",
/// so the copy reveals none of them.
/// </summary>
public sealed class SpecialCategoryFakeRule() : FakeRule(SensitiveDataType.SpecialCategory, FakeRuleKind.Seeded)
{
    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        FakeLists.Pick(FakeLists.SpecialCategoryValues, random);
}
