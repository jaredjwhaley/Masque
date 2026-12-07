using System.Text.RegularExpressions;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises apartment, suite or other units (address line 2) by header words, or by values made of a USPS secondary
/// unit designator and a number ("Apt 4B", "Ste 200", "#12"). Units of measure and business units are excluded.
/// </summary>
public sealed partial class AddressUnitDetector() : SensitiveDataDetector(
    SensitiveDataType.AddressUnit,
    headerKeywords: ["address2", "addressline2", "addr2", "addrline2", "unit", "apt", "apartment", "suite"],
    headerExclusions: ["price", "cost", "measure", "count", "quantity", "qty", "rate", "weight", "business", "organization", "organisation"],
    valueShape: Shape(),
    shapeDescription: "apartment or suite numbers",
    shapeFlagsSingleValues: false)
{
    // Either a designator word (USPS Publication 28, appendix C2) followed by a unit number, or "#" and a unit number.
    // The unit number starts with a letter or digit and may contain hyphens: 4B, 200, B-12.
    [GeneratedRegex(
        @"^(?:(?:apt|apartment|unit|ste|suite|bldg|building|fl|floor|rm|room|lot|spc|space|trlr|trailer|ph|penthouse)\.?\s*#?|#)\s*[a-z0-9][a-z0-9-]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}
