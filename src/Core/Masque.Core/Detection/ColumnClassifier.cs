using System.Globalization;
using Masque.Core.Policy;

namespace Masque.Core.Detection;

/// <summary>
/// Decides what a column holds by asking every registered <see cref="ISensitiveDataDetector"/> and weighing their
/// votes: strong votes beat weak ones; among the rest the most sensitive type wins; with no votes the column is
/// masked as free text (fail closed). Pass-through types (money, codes) only win when their values back them up.
/// Immutable and thread-safe.
/// </summary>
public sealed class ColumnClassifier
{
    /// <summary>Most sensitive first: when votes disagree, the earlier type wins. Unlisted types rank last.</summary>
    private static readonly SensitiveDataType[] SensitivityOrder =
    [
        SensitiveDataType.Ssn, SensitiveDataType.CreditCard, SensitiveDataType.DateOfBirth, SensitiveDataType.Name,
        SensitiveDataType.Email, SensitiveDataType.Phone, SensitiveDataType.IpAddress, SensitiveDataType.Url,
        SensitiveDataType.VehicleId, SensitiveDataType.SpecialCategory, SensitiveDataType.DiagnosisCode, SensitiveDataType.StreetAddress,
        SensitiveDataType.AddressUnit, SensitiveDataType.City, SensitiveDataType.County, SensitiveDataType.Zip,
        SensitiveDataType.Address, SensitiveDataType.Identifier, SensitiveDataType.BirthYear, SensitiveDataType.Age, SensitiveDataType.Date,
        SensitiveDataType.FreeText, SensitiveDataType.Year, SensitiveDataType.NonPersonalDate, SensitiveDataType.State, SensitiveDataType.Country,
        SensitiveDataType.Code, SensitiveDataType.Money, SensitiveDataType.Safe,
    ];

    /// <summary>A refined type and the general type whose vote it replaces when both vote.</summary>
    private static readonly Dictionary<SensitiveDataType, SensitiveDataType> Refinements = new()
    {
        [SensitiveDataType.NonPersonalDate] = SensitiveDataType.Date,
    };

    private readonly IReadOnlyList<ISensitiveDataDetector> _detectors;

    /// <summary>Creates a classifier over a set of detectors.</summary>
    /// <param name="detectors">The detectors to consult; several may share a type.</param>
    public ColumnClassifier(IEnumerable<ISensitiveDataDetector> detectors)
    {
        ArgumentNullException.ThrowIfNull(detectors);
        _detectors = detectors.ToList();
    }

    /// <summary>A shared classifier with the built-in detectors.</summary>
    public static ColumnClassifier Default { get; } = CreateDefault();

    /// <summary>Creates a classifier with the built-in detectors.</summary>
    /// <returns>A ready classifier.</returns>
    public static ColumnClassifier CreateDefault() => new(DefaultDetectors());

    /// <summary>The built-in detectors, one per type.</summary>
    /// <returns>A new list of detector instances.</returns>
    public static IReadOnlyList<ISensitiveDataDetector> DefaultDetectors() =>
    [
        new SsnDetector(), new DateOfBirthDetector(), new NameDetector(), new EmailDetector(), new PhoneDetector(),
        new ZipDetector(), new AddressDetector(), new StreetAddressDetector(), new AddressUnitDetector(),
        new CityDetector(), new CountyDetector(), new StateDetector(), new CountryDetector(), new IdentifierDetector(),
        new CreditCardDetector(), new IpAddressDetector(), new UrlDetector(), new VehicleIdDetector(),
        new SpecialCategoryDetector(), new DiagnosisCodeDetector(), new BirthYearDetector(), new AgeDetector(), new YearDetector(), new NonPersonalDateDetector(), new DateDetector(), new MoneyDetector(),
        new CodeDetector(),
    ];

    /// <summary>Classifies one column.</summary>
    /// <param name="index">Zero-based column position.</param>
    /// <param name="header">The column header.</param>
    /// <param name="samples">A sample of the column's values.</param>
    /// <returns>The chosen type and the reason for it.</returns>
    public ColumnPlan Classify(int index, string header, IReadOnlyList<string?> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        header ??= string.Empty;
        var values = samples.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
        var votes = new List<ColumnVote>();

        foreach (var detector in _detectors)
        {
            // A blank column backs up any type: there is nothing in it to leak.
            if (values.Count > 0 && !detector.ValuesAllow(values))
            {
                continue;
            }

            AddIfPresent(votes, detector.CheckHeader(header));
            AddIfPresent(votes, values.Count > 0 ? detector.CheckValues(values) : null);
        }

        var strongVotes = votes.Where(v => v.Strength == VoteStrength.Strong).ToList();
        var candidateVotes = strongVotes.Count > 0 ? strongVotes : votes;

        if (candidateVotes.Count == 0)
        {
            return new ColumnPlan(index, header, SensitiveDataType.FreeText, "no header or value pattern matched; masked as free text",
                DetectionConfidence.Low);
        }

        var remainingVotes = WithoutRefinedVotes(WithoutGroupsThatHaveAPart(candidateVotes).ToList()).ToList();
        var winningVote = remainingVotes.OrderBy(v => Rank(v.Category)).First();
        return new ColumnPlan(index, header, winningVote.Category, winningVote.Reason, ConfidenceOf(strongVotes.Count > 0, remainingVotes));
    }

    /// <summary>
    /// How sure the guess is: Low when only weak evidence (or none) backed it, Medium when strong votes named
    /// different types and sensitivity broke the tie, High when the strong evidence agreed.
    /// </summary>
    private static DetectionConfidence ConfidenceOf(bool hadStrongVotes, IReadOnlyList<ColumnVote> remainingVotes)
    {
        if (!hadStrongVotes)
        {
            return DetectionConfidence.Low;
        }

        var typesNamed = remainingVotes.Select(vote => vote.Category).Distinct().Count();
        return typesNamed > 1 ? DetectionConfidence.Medium : DetectionConfidence.High;
    }

    /// <summary>Whether any detector knows a column name's words, such as "Pay Date" or "EE_SSN".</summary>
    /// <param name="header">A column name.</param>
    /// <returns><see langword="true"/> when at least one detector votes on it.</returns>
    public bool RecognizesHeader(string? header) =>
        !string.IsNullOrWhiteSpace(header) && _detectors.Any(detector => detector.CheckHeader(header) is not null);

    /// <summary>Whether a column holds sensitive data: its classified type is masked under the strictest standards.</summary>
    /// <param name="header">The column header.</param>
    /// <param name="samples">A sample of the column's values.</param>
    /// <returns><see langword="true"/> when the column must be masked by default, including when nothing is known.</returns>
    public bool ContainsSensitiveData(string header, IReadOnlyList<string?> samples) =>
        Classify(0, header, samples).Category.IsSensitive();

    /// <summary>Whether one value on its own has a distinctive sensitive shape, such as an SSN or an email address.</summary>
    /// <param name="value">One value; null and blank are never sensitive.</param>
    /// <returns><see langword="true"/> when any detector flags the value.</returns>
    public bool LooksLikeSensitiveValue(string? value) => LooksLikeSensitiveValue(value, MaskingRequirements.Strictest);

    /// <summary>
    /// Whether one value on its own has a distinctive shape of a type the given standards require masked: under PCI
    /// DSS alone an email address passes, a card number doesn't.
    /// </summary>
    /// <param name="value">One value; null and blank are never sensitive.</param>
    /// <param name="requirements">What the caller's standards require masked.</param>
    /// <returns><see langword="true"/> when a detector of a masked type flags the value.</returns>
    public bool LooksLikeSensitiveValue(string? value, MaskingRequirements requirements)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        return !string.IsNullOrWhiteSpace(value)
            && _detectors.Any(detector => requirements.Masks(detector.Type) && detector.MatchesValue(value));
    }

    /// <summary>
    /// Whether a value in a column whose type is kept (shown or copied as it is) must be masked anyway: it looks like
    /// a sensitive type (a stray SSN in a code column), or it no longer looks like the kept type. Fail closed.
    /// </summary>
    /// <param name="keptType">The column's reviewed type, one the standards let stay.</param>
    /// <param name="value">One value; null and blank never need masking.</param>
    /// <param name="requirements">What the caller's standards require masked.</param>
    /// <returns><see langword="true"/> when the value must be masked.</returns>
    public bool KeptValueNeedsMasking(SensitiveDataType keptType, string? value, MaskingRequirements requirements)
    {
        ArgumentNullException.ThrowIfNull(requirements);

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        // A non-personal date would trip the Date detector's shape check below, so it is judged by its own shape: a
        // value that is a date can't also be an SSN, email or name; anything else fails closed.
        if (keptType == SensitiveDataType.NonPersonalDate)
        {
            return !DateDetector.IsDate(value);
        }

        if (LooksLikeSensitiveValue(value, requirements))
        {
            return true;
        }

        // Each kept type re-checks that the value still looks like that type; anything else fails closed.
        return keptType switch
        {
            SensitiveDataType.Money => !MoneyDetector.LooksLikeMoney([value]),
            SensitiveDataType.Code => !CodeDetector.IsCodeValue(value),
            SensitiveDataType.State => !StateDetector.IsStateOrTerritory(value),
            SensitiveDataType.Country => !CountryDetector.IsCountry(value),
            SensitiveDataType.Year or SensitiveDataType.BirthYear => !YearDetector.IsYear(value),
            SensitiveDataType.DiagnosisCode => !DiagnosisCodeDetector.IsDiagnosisCode(value),
            SensitiveDataType.Age => !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _),
            _ => false,
        };
    }

    private static void AddIfPresent(List<ColumnVote> votes, ColumnVote? vote)
    {
        if (vote is not null)
        {
            votes.Add(vote);
        }
    }

    /// <summary>
    /// Drops a group's vote when a part of that group also voted: a part names the column more precisely than the
    /// group's general word, so "AddressCity" is a City column, not a whole Address. Parts of a group never compete
    /// by sensitivity with the group itself.
    /// </summary>
    private static IEnumerable<ColumnVote> WithoutGroupsThatHaveAPart(IReadOnlyList<ColumnVote> votes)
    {
        // The groups that have at least one of their parts among the votes, e.g. {Address} when City voted.
        var groupsWithAPartVoting = votes
            .Where(vote => vote.Category.GroupOf() != vote.Category)
            .Select(vote => vote.Category.GroupOf())
            .ToHashSet();

        return votes.Where(vote => !groupsWithAPartVoting.Contains(vote.Category));
    }

    /// <summary>
    /// Drops the vote of a general type when a refinement of it also voted: a pay-date header names the column more
    /// precisely than the word "date", so it is a <see cref="SensitiveDataType.NonPersonalDate"/>. The refinement's
    /// own detector already refused headers that tie the date to a person.
    /// </summary>
    private static IEnumerable<ColumnVote> WithoutRefinedVotes(IReadOnlyList<ColumnVote> votes)
    {
        var refinedTypes = votes
            .Where(vote => Refinements.ContainsKey(vote.Category))
            .Select(vote => Refinements[vote.Category])
            .ToHashSet();

        return votes.Where(vote => !refinedTypes.Contains(vote.Category));
    }

    private static int Rank(SensitiveDataType type)
    {
        var rank = Array.IndexOf(SensitivityOrder, type);
        return rank < 0 ? int.MaxValue : rank;
    }
}
