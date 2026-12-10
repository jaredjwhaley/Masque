using System.Text.RegularExpressions;
using Masque.Core.Detection;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Splits a one-line US address ("123 Main St, Apt 4B, Dallas, TX 75201") into street, unit, city, state and ZIP, so
/// each part is faked by its own rule and the state, which Safe Harbor lets stay, is kept. The address must have a
/// house number, commas between its parts and a real state; anything else isn't split and is faked whole.
/// </summary>
public sealed partial class AddressSplitter : IFakeSplitter
{
    /// <inheritdoc />
    public SensitiveDataType Category => SensitiveDataType.Address;

    /// <inheritdoc />
    public IReadOnlyList<FakePart>? Split(string rawValue)
    {
        ArgumentNullException.ThrowIfNull(rawValue);

        var match = AddressPattern().Match(rawValue);
        if (!match.Success || !StateDetector.IsStateOrTerritory(match.Groups["state"].Value))
        {
            return null;
        }

        // The named parts in the order they appear; the text between them (commas, spaces) is kept as it is.
        (string Group, SensitiveDataType? Category)[] partGroups =
        [
            ("street", SensitiveDataType.StreetAddress), ("unit", SensitiveDataType.AddressUnit),
            ("city", SensitiveDataType.City), ("state", null), ("zip", SensitiveDataType.Zip),
        ];

        var parts = new List<FakePart>();
        var position = 0;
        foreach (var (groupName, category) in partGroups)
        {
            var group = match.Groups[groupName];
            if (!group.Success)
            {
                continue;
            }

            if (group.Index > position)
            {
                parts.Add(new FakePart(null, rawValue[position..group.Index]));
            }

            parts.Add(new FakePart(category, group.Value));
            position = group.Index + group.Length;
        }

        if (position < rawValue.Length)
        {
            parts.Add(new FakePart(null, rawValue[position..]));
        }

        return parts;
    }

    /// <summary>
    /// House number and street; optionally a unit (Apt, Unit, Suite, Ste, #); a city without digits; a state; and
    /// optionally a ZIP or ZIP+4. Parts are separated by commas, the ZIP from the state by spaces.
    /// </summary>
    [GeneratedRegex(
        @"^\s*(?<street>\d+[A-Za-z]?\s+[^,]+?)\s*,\s*(?:(?<unit>(?:apt|apartment|unit|suite|ste|#)\.?\s*[A-Za-z0-9-]+)\s*,\s*)?(?<city>[^,\d]+?)\s*,\s*(?<state>[A-Za-z][A-Za-z .]*?)(?:\s+(?<zip>\d{5}(?:-\d{4})?))?\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex AddressPattern();
}
