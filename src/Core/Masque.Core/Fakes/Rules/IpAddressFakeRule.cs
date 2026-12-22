using System.Globalization;
using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// IP addresses come from ranges never routed on the internet: IPv4 from 198.18.0.0/15 (reserved for benchmark
/// testing, RFC 2544; 131,072 addresses) and IPv6 from 2001:db8::/32 (reserved for documentation, RFC 3849).
/// </summary>
public sealed class IpAddressFakeRule() : FakeRule(SensitiveDataType.IpAddress, FakeRuleKind.Stored)
{
    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToLowerInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        if (rawValue.Contains(':', StringComparison.Ordinal))
        {
            var groups = Enumerable.Range(0, 6).Select(_ => TokenText.RandomHex(random, 4).ToLowerInvariant());
            return $"2001:db8:{string.Join(':', groups)}";
        }

        // Last part 1-254: 0 and 255 are often refused as network and broadcast addresses.
        return string.Create(CultureInfo.InvariantCulture, $"198.{18 + random.Next(2)}.{random.Next(256)}.{1 + random.Next(254)}");
    }
}
