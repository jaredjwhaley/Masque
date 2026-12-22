namespace Masque.Core.Policy;

/// <summary>
/// A privacy law or industry standard a policy says its data falls under. Each one requires some types masked; a
/// policy naming several masks what any of them requires. Stored in policy files by name, so never rename a member.
/// </summary>
public enum PrivacyStandard
{
    /// <summary>
    /// HIPAA's Safe Harbor method (45 CFR 164.514(b)(2)): remove 18 identifiers. Years, states, diagnoses and race may
    /// stay; ages over 89, and birth years that point to them, are grouped.
    /// </summary>
    HipaaSafeHarbor,

    /// <summary>PCI DSS, the card industry's standard: card numbers must be unreadable wherever they are stored or shown.</summary>
    PciDss,

    /// <summary>
    /// GDPR. It has no list of safe fields: masked data is still personal data (Recital 26). Masque's reading masks
    /// the identifiers HIPAA lists plus the Art. 9 special categories, health data included. It can only make output
    /// safer, never "anonymous" in GDPR's sense.
    /// </summary>
    Gdpr,
}

/// <summary>What a standard requires done with a type's values. Ordered from least to most strict.</summary>
public enum MaskingTreatment
{
    /// <summary>The values may stay as they are.</summary>
    Keep,

    /// <summary>The values may stay only in a coarser form, such as ages over 89 shown as "90+".</summary>
    Generalize,

    /// <summary>The values must be replaced by tokens.</summary>
    Mask,
}

/// <summary>
/// What a set of privacy standards requires for each type: the strictest treatment any of them asks for. Naming no
/// standard applies every one, so a policy that forgets to say fails closed. Immutable and thread-safe.
/// </summary>
public sealed class MaskingRequirements
{
    private MaskingRequirements(IReadOnlySet<PrivacyStandard> standards)
    {
        Standards = standards;
    }

    /// <summary>Every known standard at once: the default when a policy names none.</summary>
    public static MaskingRequirements Strictest { get; } = new(Enum.GetValues<PrivacyStandard>().ToHashSet());

    /// <summary>The standards these requirements come from.</summary>
    public IReadOnlySet<PrivacyStandard> Standards { get; }

    /// <summary>The requirements of a set of standards.</summary>
    /// <param name="standards">The standards that apply; null or empty means every standard.</param>
    /// <returns>The combined requirements.</returns>
    public static MaskingRequirements For(IEnumerable<PrivacyStandard>? standards)
    {
        var standardSet = standards?.ToHashSet() ?? [];
        return standardSet.Count == 0 ? Strictest : new MaskingRequirements(standardSet);
    }

    /// <summary>The strictest treatment any of the standards requires for a type.</summary>
    /// <param name="type">The column's type.</param>
    /// <returns><see cref="MaskingTreatment.Keep"/> when no standard requires anything.</returns>
    public MaskingTreatment TreatmentOf(SensitiveDataType type) =>
        // MaskingTreatment is ordered least to most strict, so the largest value is the strictest.
        Standards.Select(standard => RequiredBy(standard, type)).DefaultIfEmpty(MaskingTreatment.Keep).Max();

    /// <summary>Whether values of a type must be masked or generalized rather than shown as they are.</summary>
    /// <param name="type">The column's type.</param>
    /// <returns><see langword="true"/> unless every standard lets the values stay.</returns>
    public bool Masks(SensitiveDataType type) => TreatmentOf(type) != MaskingTreatment.Keep;

    /// <summary>What one standard requires for one type.</summary>
    private static MaskingTreatment RequiredBy(PrivacyStandard standard, SensitiveDataType type) => standard switch
    {
        PrivacyStandard.HipaaSafeHarbor => HipaaSafeHarbor(type),
        PrivacyStandard.PciDss => type is SensitiveDataType.CreditCard or SensitiveDataType.FreeText
            ? MaskingTreatment.Mask
            : MaskingTreatment.Keep,
        PrivacyStandard.Gdpr => Gdpr(type),

        // A standard this version doesn't know (a newer policy file read by older code) masks everything: fail closed.
        _ => MaskingTreatment.Mask,
    };

    /// <summary>
    /// Safe Harbor's 18 identifiers (45 CFR 164.514(b)(2)(i)): names, places smaller than a state, every date element
    /// but the year, phone, email, SSN and other numbers, IP and URL, vehicle and device ids. Free text could hold any
    /// of them. Ages over 89 and birth years pointing to them may be grouped instead of removed.
    /// </summary>
    private static MaskingTreatment HipaaSafeHarbor(SensitiveDataType type) => type switch
    {
        SensitiveDataType.Age or SensitiveDataType.BirthYear => MaskingTreatment.Generalize,
        _ when IsHipaaIdentifier(type) => MaskingTreatment.Mask,
        _ => MaskingTreatment.Keep,
    };

    /// <summary>Masque's reading of GDPR: the same identifiers, plus special categories and health data (Art. 9).</summary>
    private static MaskingTreatment Gdpr(SensitiveDataType type) =>
        IsHipaaIdentifier(type) || type is SensitiveDataType.SpecialCategory or SensitiveDataType.DiagnosisCode
            ? MaskingTreatment.Mask
            : MaskingTreatment.Keep;

    private static bool IsHipaaIdentifier(SensitiveDataType type) => type is
        SensitiveDataType.Name or SensitiveDataType.Ssn or SensitiveDataType.DateOfBirth or SensitiveDataType.Date
        or SensitiveDataType.Address or SensitiveDataType.StreetAddress or SensitiveDataType.AddressUnit
        or SensitiveDataType.City or SensitiveDataType.County or SensitiveDataType.Zip or SensitiveDataType.Email
        or SensitiveDataType.Phone or SensitiveDataType.Identifier or SensitiveDataType.CreditCard
        or SensitiveDataType.IpAddress or SensitiveDataType.Url or SensitiveDataType.VehicleId
        or SensitiveDataType.FreeText;
}
