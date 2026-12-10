using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Free text (notes, comments) is replaced whole by neutral text such as <c>Sample text 1A2B3C4D</c>. It has no
/// structure to keep, and any of its words could identify someone.
/// </summary>
public sealed class FreeTextFakeRule() : FakeRule(SensitiveDataType.FreeText, FakeRuleKind.Stored)
{
    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) => $"Sample text {TokenText.RandomHex(random, 8)}";
}
