using System.Collections.Frozen;
using System.Reflection;

namespace Masque.Core.Detection;

/// <summary>
/// Public-domain U.S. Census lists embedded in this assembly (<c>Detection/Data/*.txt</c>): first names, surnames and
/// city names. Detectors use them to recognise values that have no fixed shape. Loaded once, read-only, thread-safe.
/// </summary>
internal static class ReferenceLists
{
    /// <summary>First names from the 1990 Census (female and male), three letters or longer.</summary>
    public static FrozenSet<string> FirstNames { get; } = Load("FirstNames.txt");

    /// <summary>The 5,000 most common surnames from the 2010 Census.</summary>
    public static FrozenSet<string> Surnames { get; } = Load("Surnames.txt");

    /// <summary>Incorporated U.S. places of 25,000 people or more (2023 Census estimates), without "city" or "town".</summary>
    public static FrozenSet<string> Cities { get; } = Load("Cities.txt");

    /// <summary>Reads one embedded list: one entry per line, <c>#</c> lines are comments. Matching ignores case.</summary>
    private static FrozenSet<string> Load(string fileName)
    {
        var resourceName = $"Masque.Core.Detection.Data.{fileName}";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded list {resourceName} is missing from Masque.Core.");
        using var reader = new StreamReader(stream);

        var entries = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && !line.StartsWith('#'))
            {
                entries.Add(line.Trim());
            }
        }

        return entries.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}
