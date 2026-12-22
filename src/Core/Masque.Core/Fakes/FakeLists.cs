using Masque.Core.Detection;

namespace Masque.Core.Fakes;

/// <summary>
/// The word lists fakes are drawn from. Names and cities are the public-domain Census lists the detectors use; the
/// rest are short made-up lists. Seeded fakes pick by position, so entries must only ever be added at the end:
/// reordering or removing one changes fakes made before.
/// </summary>
internal static class FakeLists
{
    /// <summary>Census first names, in file order.</summary>
    public static IReadOnlyList<string> FirstNames { get; } = ReferenceLists.LoadInFileOrder("FirstNames.txt");

    /// <summary>Census surnames, in file order.</summary>
    public static IReadOnlyList<string> Surnames { get; } = ReferenceLists.LoadInFileOrder("Surnames.txt");

    /// <summary>Census city names, in file order.</summary>
    public static IReadOnlyList<string> Cities { get; } = ReferenceLists.LoadInFileOrder("Cities.txt");

    /// <summary>Street names (tree, place and president names common across the US). "Main" is left out on purpose.</summary>
    public static IReadOnlyList<string> StreetNames { get; } =
    [
        "Oak", "Maple", "Cedar", "Pine", "Elm", "Willow", "Birch", "Walnut", "Chestnut", "Spruce",
        "Lake", "Hill", "Park", "River", "Meadow", "Forest", "Sunset", "Ridge", "Valley", "Spring",
        "Washington", "Lincoln", "Jefferson", "Madison", "Jackson", "Franklin", "Adams", "Monroe", "Highland", "Fairview",
        "Church", "Mill", "Center", "Prospect", "Orchard", "Laurel", "Hickory", "Magnolia", "Dogwood", "Sycamore",
        "Cherry", "Holly", "Juniper", "Aspen", "Cypress", "Poplar", "Hawthorn", "Linden", "Redwood", "Sequoia",
        "Bluebird", "Cardinal", "Heron", "Falcon", "Sparrow", "Robin", "Quail", "Pheasant", "Meadowlark", "Kingfisher",
        "Canyon", "Prairie", "Harbor", "Summit", "Brook", "Creek", "Grove", "Glen", "Bay", "Shore",
    ];

    /// <summary>Street suffixes in their usual postal abbreviations.</summary>
    public static IReadOnlyList<string> StreetSuffixes { get; } = ["St", "Ave", "Rd", "Dr", "Ln", "Blvd", "Ct", "Way", "Pl"];

    /// <summary>County names that occur in many states, so no single county is pointed to.</summary>
    public static IReadOnlyList<string> CountyNames { get; } =
    [
        "Washington", "Jefferson", "Franklin", "Lincoln", "Jackson", "Madison", "Clay", "Monroe", "Marion", "Wayne",
        "Union", "Montgomery", "Greene", "Warren", "Marshall", "Polk", "Hamilton", "Johnson", "Lee", "Douglas",
    ];

    /// <summary>Common, harmless ICD-10 codes (routine exams, colds, back pain).</summary>
    public static IReadOnlyList<string> DiagnosisCodes { get; } =
        ["Z00.00", "Z00.01", "J06.9", "M54.50", "R51.9", "K21.9", "J30.9", "Z23", "H52.4", "L70.0"];

    /// <summary>Neutral answers for a special-category value (race, religion and the like).</summary>
    public static IReadOnlyList<string> SpecialCategoryValues { get; } = ["Not specified", "Declined to state"];

    /// <summary>Host names for fake URLs, all under the reserved <c>example.invalid</c> domain.</summary>
    public static IReadOnlyList<string> UrlHosts { get; } = ["www", "portal", "app", "files", "docs"];

    /// <summary>Picks one entry.</summary>
    /// <param name="list">The list to pick from.</param>
    /// <param name="random">The random source.</param>
    /// <returns>An entry.</returns>
    public static string Pick(IReadOnlyList<string> list, IRandomSource random) => list[random.Next(list.Count)];
}
