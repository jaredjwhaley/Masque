using System.Diagnostics.CodeAnalysis;
using Masque.Core.Fakes.Rules;
using Masque.Core.Rules;
using Masque.Core.Vault;

namespace Masque.Core.Fakes;

/// <summary>
/// Replaces real values with realistic fakes for a fake copy of a data file. The same real value always gets the same
/// fake, through a fakes vault kept apart from the token vault, so joins between files and a test system's history
/// still line up. A fake is never the real value, and never a token: Masque turns a token written through it back into
/// its real value, so a fake that was also a token could put real data into the copy. Not thread-safe.
/// </summary>
public sealed class FakeMaker
{
    /// <summary>How many candidates a rule may offer before the maker gives up.</summary>
    public const int MaxAttempts = 100;

    /// <summary>Length of a seeded rule's stored seed, in hexadecimal characters (128 bits).</summary>
    private const int SeedLength = 32;

    private readonly ITokenVault _fakeVault;
    private readonly ITokenVault _tokenVault;
    private readonly IRandomSource _random;
    private readonly Dictionary<SensitiveDataType, IFakeRule> _rules = [];
    private readonly Dictionary<SensitiveDataType, IFakeSplitter> _splitters = [];

    /// <summary>Creates a maker with an explicit rule set.</summary>
    /// <param name="fakeVault">Where fakes (and seeds) are stored. Never the token vault.</param>
    /// <param name="tokenVault">The token vault, only read: fakes that are tokens are rejected.</param>
    /// <param name="random">Random source for new fakes and seeds.</param>
    /// <param name="rules">At most one rule per type. Types without a rule get a placeholder.</param>
    /// <param name="splitters">At most one splitter per composite type.</param>
    /// <exception cref="ArgumentException">Two rules or two splitters share a type, or both vaults are one object.</exception>
    public FakeMaker(
        ITokenVault fakeVault,
        ITokenVault tokenVault,
        IRandomSource random,
        IEnumerable<IFakeRule> rules,
        IEnumerable<IFakeSplitter> splitters)
    {
        ArgumentNullException.ThrowIfNull(fakeVault);
        ArgumentNullException.ThrowIfNull(tokenVault);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(splitters);

        if (ReferenceEquals(fakeVault, tokenVault))
        {
            throw new ArgumentException("Fakes must be kept in their own vault, apart from tokens.", nameof(fakeVault));
        }

        _fakeVault = fakeVault;
        _tokenVault = tokenVault;
        _random = random;

        foreach (var rule in rules)
        {
            if (!_rules.TryAdd(rule.Category, rule))
            {
                throw new ArgumentException($"More than one fake rule for type {rule.Category}.", nameof(rules));
            }
        }

        foreach (var splitter in splitters)
        {
            if (!_splitters.TryAdd(splitter.Category, splitter))
            {
                throw new ArgumentException($"More than one splitter for type {splitter.Category}.", nameof(splitters));
            }
        }
    }

    /// <summary>Creates a maker with the built-in rules from <see cref="DefaultRules"/>.</summary>
    /// <param name="fakeVault">Where fakes are stored. Never the token vault.</param>
    /// <param name="tokenVault">The token vault, only read.</param>
    /// <param name="random">Random source; use <see cref="CryptoRandomSource.Shared"/> outside tests.</param>
    /// <param name="timeProvider">Clock for the birth-year cutoff.</param>
    /// <returns>A ready maker.</returns>
    public static FakeMaker CreateDefault(ITokenVault fakeVault, ITokenVault tokenVault, IRandomSource random, TimeProvider timeProvider) =>
        new(fakeVault, tokenVault, random, DefaultRules(timeProvider), [new AddressSplitter()]);

    /// <summary>The built-in fake rules. Types not listed get a placeholder.</summary>
    /// <param name="timeProvider">Clock for the birth-year cutoff.</param>
    /// <returns>A new list of rule instances.</returns>
    public static IReadOnlyList<IFakeRule> DefaultRules(TimeProvider timeProvider) =>
    [
        new SsnFakeRule(),
        new PhoneFakeRule(),
        new EmailFakeRule(),
        new NameFakeRule(),
        new IdentifierFakeRule(),
        new CreditCardFakeRule(),
        new VehicleIdFakeRule(),
        new IpAddressFakeRule(),
        new UrlFakeRule(),
        new StreetAddressFakeRule(),
        new AddressFakeRule(),
        new AddressUnitFakeRule(),
        new CityFakeRule(),
        new CountyFakeRule(),
        new ZipFakeRule(),
        new DateFakeRule(SensitiveDataType.Date),
        new DateFakeRule(SensitiveDataType.DateOfBirth),
        new AgeFakeRule(),
        new BirthYearFakeRule(timeProvider),
        new DiagnosisCodeFakeRule(),
        new SpecialCategoryFakeRule(),
        new FreeTextFakeRule(),
    ];

    /// <summary>
    /// Starts a batch, so new fakes are saved in groups instead of one by one. Dispose it before writing out anything
    /// that holds the fakes.
    /// </summary>
    /// <returns>The batch; disposing it saves.</returns>
    public IDisposable BeginBatch() => _fakeVault.BeginBatch();

    /// <summary>Returns the fake for a real value, creating and storing one the first time the value is seen.</summary>
    /// <param name="category">The value's type. Call only for types to be faked; kept types are the caller's call.</param>
    /// <param name="rawValue">The real value. Null, empty and whitespace-only values are returned unchanged.</param>
    /// <returns>The fake.</returns>
    /// <exception cref="TokenSpaceExhaustedException">The rule could not find a usable fake.</exception>
    [return: NotNullIfNotNull(nameof(rawValue))]
    public string? MakeFake(SensitiveDataType category, string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return rawValue;
        }

        // A composite value (a whole address) is faked part by part when it can be split, so its city gets the same
        // fake as that city in a City column; otherwise it falls through to its own rule and is replaced whole.
        if (_splitters.TryGetValue(category, out var splitter) && splitter.Split(rawValue) is { } parts)
        {
            return string.Concat(parts.Select(part => part.Category is { } partCategory ? MakeFake(partCategory, part.Text) : part.Text));
        }

        var rule = GetRule(category);
        return rule.Kind switch
        {
            // Computed rules use no randomness; the seeded source is only there to satisfy the signature.
            FakeRuleKind.Computed => rule.CreateFake(rawValue, new FakeRandom(string.Empty), attempt: 0),
            FakeRuleKind.Seeded => MakeSeededFake(rule, rawValue),
            _ => MakeStoredFake(rule, rawValue),
        };
    }

    /// <summary>Finds the rule for a type; a type without one gets a placeholder (fail closed).</summary>
    private IFakeRule GetRule(SensitiveDataType category)
    {
        if (!_rules.TryGetValue(category, out var rule))
        {
            rule = new PlaceholderFakeRule(category);
            _rules.Add(category, rule);
        }

        return rule;
    }

    /// <summary>Reuses the stored fake, or generates, checks and stores a new one no other value has.</summary>
    private string MakeStoredFake(IFakeRule rule, string rawValue)
    {
        var normalized = rule.Normalize(rawValue);

        if (_fakeVault.TryGetToken(rule.Category, normalized, out var storedFake))
        {
            return rule.Reshape(storedFake, rawValue);
        }

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var candidate = rule.CreateFake(rawValue, _random, attempt);

            // Never the real value; never a fake already given to another value (the vault refuses those anyway);
            // never a token, which Masque's write path would turn back into a real value.
            if (IsSameValue(rule, candidate, rawValue)
                || _fakeVault.ContainsToken(rule.Category, candidate)
                || _tokenVault.ContainsToken(rule.Category, candidate))
            {
                continue;
            }

            _fakeVault.Add(rule.Category, normalized, candidate);
            return rule.Reshape(candidate, rawValue);
        }

        throw new TokenSpaceExhaustedException(rule.Category, MaxAttempts);
    }

    /// <summary>
    /// Computes the fake from the value's stored seed (made the first time the value is seen), so every run draws the
    /// same random numbers and gets the same fake. Retries draw on from the same sequence, so they repeat too.
    /// </summary>
    private string MakeSeededFake(IFakeRule rule, string rawValue)
    {
        var normalized = rule.Normalize(rawValue);

        if (!_fakeVault.TryGetToken(rule.Category, normalized, out var seed))
        {
            seed = CreateSeed(rule.Category);
            _fakeVault.Add(rule.Category, normalized, seed);
        }
        else if (!IsSeed(seed))
        {
            // Stored as a finished fake before this rule used seeds (names did); kept, so new copies match old ones.
            return rule.Reshape(seed, rawValue);
        }

        var seededRandom = new FakeRandom(seed);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var candidate = rule.CreateFake(rawValue, seededRandom, attempt);
            if (!IsSameValue(rule, candidate, rawValue))
            {
                return candidate;
            }
        }

        throw new TokenSpaceExhaustedException(rule.Category, MaxAttempts);
    }

    /// <summary>Whether a stored entry is a seed (32 hexadecimal characters) rather than a finished fake.</summary>
    private static bool IsSeed(string storedEntry) => storedEntry.Length == SeedLength && storedEntry.All(char.IsAsciiHexDigit);

    /// <summary>A random seed no other value of the type has (the vault keeps each stored entry unique).</summary>
    private string CreateSeed(SensitiveDataType category)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var seed = TokenText.RandomHex(_random, SeedLength);
            if (!_fakeVault.ContainsToken(category, seed))
            {
                return seed;
            }
        }

        throw new TokenSpaceExhaustedException(category, MaxAttempts);
    }

    /// <summary>Whether a candidate is the real value, in any spelling the rule treats as the same.</summary>
    private static bool IsSameValue(IFakeRule rule, string candidate, string rawValue) =>
        string.Equals(candidate.Trim(), rawValue.Trim(), StringComparison.OrdinalIgnoreCase)
        || string.Equals(rule.Normalize(candidate), rule.Normalize(rawValue), StringComparison.OrdinalIgnoreCase);
}
