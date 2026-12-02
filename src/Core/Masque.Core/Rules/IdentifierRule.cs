using System.Text;

namespace Masque.Core.Rules;

/// <summary>
/// Identifiers keep their shape: each digit becomes a random digit, each letter a random letter of the same case,
/// and punctuation stays. <c>AB-1234</c> might become <c>QX-8051</c>, so length checks and formats still pass.
/// </summary>
public sealed class IdentifierRule : ITokenRule
{
    /// <inheritdoc />
    public SensitiveDataType Category => SensitiveDataType.Identifier;

    /// <inheritdoc />
    public TokenRuleKind Kind => TokenRuleKind.Vaulted;

    /// <inheritdoc />
    public string Normalize(string rawValue) => rawValue.Trim();

    /// <inheritdoc />
    public string CreateToken(string normalized, IRandomSource random, int attempt)
    {
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            builder.Append(character switch
            {
                _ when char.IsAsciiDigit(character) => (char)('0' + random.Next(10)),
                _ when char.IsAsciiLetterUpper(character) => (char)('A' + random.Next(26)),
                _ when char.IsAsciiLetterLower(character) => (char)('a' + random.Next(26)),
                _ => character,
            });
        }

        return builder.ToString();
    }
}
