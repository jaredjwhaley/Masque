using System.Text.RegularExpressions;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises house number and street (address line 1) by header words, or by values that start with a house number
/// and contain a USPS street suffix (St, Ave, Blvd...).
/// </summary>
public sealed partial class StreetAddressDetector() : SensitiveDataDetector(
    SensitiveDataType.StreetAddress,
    headerKeywords: ["street", "address1", "addressline1", "addr1", "addrline1"],
    valueShape: Shape(),
    shapeDescription: "street addresses",
    shapeFlagsSingleValues: false)
{
    /// <summary>Whether a value is a house number and street.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> when it has the shape of a street address.</returns>
    public static bool IsStreetAddress(string? value) => value is not null && Shape().IsMatch(value.Trim());

    // Reading the pattern left to right:
    //   ^\d+[a-z]?(?:-\d+)?   a house number such as 123, 12B or 45-10
    //   \s+[a-z0-9][^,]*?\s+  at least one word of street name ("W Park"), so "10 Ct" (a count) doesn't match
    //   (?:st|street|...)\.?  a common USPS Publication 28 street suffix, with an optional period
    //   (?:[\s,].*)?$         anything after it, such as ", Apt 4"
    // \b (word boundary) keeps "St" from matching inside a longer word like "Stone".
    [GeneratedRegex(
        @"^\d+[a-z]?(?:-\d+)?\s+[a-z0-9][^,]*?\s+(?:st|street|ave|avenue|rd|road|dr|drive|ln|lane|blvd|boulevard|ct|court|way|pl|place|pkwy|parkway|hwy|highway|cir|circle|ter|terrace|trl|trail|loop|sq|square)\b\.?(?:[\s,].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}
