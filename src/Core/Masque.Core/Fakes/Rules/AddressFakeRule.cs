namespace Masque.Core.Fakes.Rules;

/// <summary>
/// A whole address that can't be split into parts (see <see cref="AddressSplitter"/>) is replaced whole by a made-up
/// street and city (<c>1482 Maple Ave, Springfield</c>), in the real value's case. Nothing of the real value is kept,
/// since its parts couldn't be told apart.
/// </summary>
public sealed class AddressFakeRule() : FakeRule(SensitiveDataType.Address, FakeRuleKind.Stored)
{
    /// <inheritdoc />
    public override string Normalize(string rawValue) => string.Join(' ', rawValue.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        $"{StreetAddressFakeRule.CreateStreet(random)}, {FakeLists.Pick(FakeLists.Cities, random)}";

    /// <inheritdoc />
    public override string Reshape(string storedFake, string rawValue) => FakeText.MatchCase(storedFake, rawValue);
}
