namespace Masque.Core.Fakes.Rules;

/// <summary>
/// The fallback for a type without a realistic fake rule: a placeholder such as <c>[SSN-1A2B3C4D]</c>, so the real
/// value is hidden even though the placeholder may fail a format check (fail closed).
/// </summary>
/// <param name="category">The type to replace.</param>
public sealed class PlaceholderFakeRule(SensitiveDataType category) : FakeRule(category, FakeRuleKind.Stored)
{
    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) => FakeText.Placeholder(Category, random);
}
