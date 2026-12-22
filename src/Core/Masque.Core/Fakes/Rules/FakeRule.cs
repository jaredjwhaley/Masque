namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Base for the built-in fake rules: trims a value to normalize it and stores fakes already in their final layout.
/// Rules whose values have spellings (SSNs with and without dashes) override both.
/// </summary>
/// <param name="category">The type the rule handles.</param>
/// <param name="kind">How the maker keeps the rule's fakes consistent.</param>
public abstract class FakeRule(SensitiveDataType category, FakeRuleKind kind) : IFakeRule
{
    /// <inheritdoc />
    public SensitiveDataType Category { get; } = category;

    /// <inheritdoc />
    public FakeRuleKind Kind { get; } = kind;

    /// <inheritdoc />
    public virtual string Normalize(string rawValue)
    {
        ArgumentNullException.ThrowIfNull(rawValue);
        return rawValue.Trim();
    }

    /// <inheritdoc />
    public abstract string CreateFake(string rawValue, IRandomSource random, int attempt);

    /// <inheritdoc />
    public virtual string Reshape(string storedFake, string rawValue) => storedFake;
}
