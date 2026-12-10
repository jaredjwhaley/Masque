using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Identifiers keep their shape: each digit becomes a random digit, each letter a random letter of the same case,
/// punctuation stays (<c>EMP-00412</c> might become <c>QXR-80517</c>), so length and format checks still pass. Built on
/// <see cref="IdentifierRule"/>, whose tokens have the same shape; the maker rejects a fake that is also a token.
/// </summary>
public sealed class IdentifierFakeRule() : FakeRule(SensitiveDataType.Identifier, FakeRuleKind.Stored)
{
    private readonly IdentifierRule _shapeKeeper = new();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        _shapeKeeper.CreateToken(rawValue.Trim(), random, attempt);
}
