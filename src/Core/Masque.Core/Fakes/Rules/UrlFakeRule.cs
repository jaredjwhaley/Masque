using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// URLs point to the reserved <c>example.invalid</c> domain, which never resolves, keeping the real value's scheme
/// (<c>https://</c>) when it has one.
/// </summary>
public sealed class UrlFakeRule() : FakeRule(SensitiveDataType.Url, FakeRuleKind.Stored)
{
    private const string SchemeSeparator = "://";

    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToLowerInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var trimmed = rawValue.Trim();
        var schemeEnd = trimmed.IndexOf(SchemeSeparator, StringComparison.Ordinal);
        var scheme = schemeEnd > 0 ? trimmed[..(schemeEnd + SchemeSeparator.Length)].ToLowerInvariant() : string.Empty;

        return $"{scheme}{FakeLists.Pick(FakeLists.UrlHosts, random)}.example.invalid/{TokenText.RandomHex(random, 8).ToLowerInvariant()}";
    }
}
