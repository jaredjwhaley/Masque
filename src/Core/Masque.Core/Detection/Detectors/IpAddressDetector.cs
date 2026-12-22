using System.Net;
using System.Text.RegularExpressions;

namespace Masque.Core.Detection;

/// <summary>Recognises IP addresses by header words, or by IPv4 (four numbers 0-255) and IPv6 values.</summary>
public sealed partial class IpAddressDetector() : SensitiveDataDetector(
    SensitiveDataType.IpAddress,
    headerKeywords: ["ip", "ipaddress", "ipaddr", "clientip", "remoteip"])
{
    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, IsIpAddress, "IP addresses", VoteStrength.Strong);

    /// <inheritdoc />
    public override bool MatchesValue(string value) => IsIpAddress(value);

    /// <summary>Whether a value is an IPv4 address (each part 0-255) or an IPv6 address (two or more colons).</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for an IP address.</returns>
    public static bool IsIpAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (Ipv4Shape().IsMatch(trimmed))
        {
            return trimmed.Split('.').All(part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture) <= 255);
        }

        // IPv6 needs at least two colons, which keeps times like 10:30 out; IPAddress.TryParse checks the rest.
        return trimmed.Count(c => c == ':') >= 2 && IPAddress.TryParse(trimmed, out var address)
            && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
    }

    [GeneratedRegex(@"^\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}$")]
    private static partial Regex Ipv4Shape();
}
