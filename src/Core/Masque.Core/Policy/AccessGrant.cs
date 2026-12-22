namespace Masque.Core.Policy;

/// <summary>
/// What one caller may do: which privacy standards their data falls under, which sensitive types they see as real
/// values, and whether they may write. Everything the standards require masked that is not listed comes back as
/// tokens. A request can only make a grant stricter: fewer raw types, more standards.
/// </summary>
public sealed class AccessGrant
{
    /// <summary>Creates a grant.</summary>
    /// <param name="rawTypes">Sensitive types the caller sees as real values.</param>
    /// <param name="canWrite">Whether the caller may run INSERT, UPDATE and DELETE.</param>
    /// <param name="standards">The privacy standards that apply; null or empty applies every standard (fail closed).</param>
    public AccessGrant(IEnumerable<SensitiveDataType> rawTypes, bool canWrite, IEnumerable<PrivacyStandard>? standards = null)
        : this(rawTypes, canWrite, MaskingRequirements.For(standards))
    {
    }

    private AccessGrant(IEnumerable<SensitiveDataType> rawTypes, bool canWrite, MaskingRequirements requirements)
    {
        ArgumentNullException.ThrowIfNull(rawTypes);

        RawTypes = rawTypes.ToHashSet();
        CanWrite = canWrite;
        Requirements = requirements;
    }

    /// <summary>Sees nothing sensitive raw and may not write. The fail-closed default.</summary>
    public static AccessGrant None { get; } = new([], canWrite: false);

    /// <summary>Sensitive types the caller sees as real values.</summary>
    public IReadOnlySet<SensitiveDataType> RawTypes { get; }

    /// <summary>Whether the caller may run INSERT, UPDATE and DELETE.</summary>
    public bool CanWrite { get; }

    /// <summary>What the caller's privacy standards require masked.</summary>
    public MaskingRequirements Requirements { get; }

    /// <summary>The privacy standards that apply to the caller's data.</summary>
    public IReadOnlySet<PrivacyStandard> Standards => Requirements.Standards;

    /// <summary>
    /// Whether values of a type reach the caller unmasked: types the caller's standards don't require masked always
    /// do, and a granted group (such as <see cref="SensitiveDataType.Address"/>) shows every type in it.
    /// </summary>
    /// <param name="type">The column's type.</param>
    /// <returns><see langword="true"/> when the type is shown raw.</returns>
    public bool Shows(SensitiveDataType type) => !Requirements.Masks(type) || RawTypes.Covers(type);

    /// <summary>
    /// Adds standards for one session or query, which can only mask more: the policy's standards always stay.
    /// </summary>
    /// <param name="additional">Standards to add, or <see langword="null"/> for none.</param>
    /// <returns>This grant when nothing is added; otherwise a grant under both sets of standards.</returns>
    public AccessGrant WithAddedStandards(IEnumerable<PrivacyStandard>? additional)
    {
        if (additional is null)
        {
            return this;
        }

        // A union never drops a standard, so the result is at least as strict as this grant.
        var combined = Standards.Union(additional).ToHashSet();
        return combined.SetEquals(Standards) ? this : new AccessGrant(RawTypes, CanWrite, MaskingRequirements.For(combined));
    }

    /// <summary>
    /// Limits the grant to the types a request asks for; types not granted stay masked. Groups count on both sides,
    /// so the result is the narrower of the two: a request for City on an Address grant keeps City, and a request for
    /// Address on a City grant also keeps only City.
    /// </summary>
    /// <param name="requested">Types the request wants raw, or <see langword="null"/> for no limit.</param>
    /// <returns>This grant when <paramref name="requested"/> is null; otherwise the overlap.</returns>
    public AccessGrant Narrow(IEnumerable<SensitiveDataType>? requested)
    {
        if (requested is null)
        {
            return this;
        }

        var requestedTypes = requested.ToHashSet();

        // Keep each granted type the request covers, plus each requested type the grant covers. Each side brings
        // only its own, narrower names, so the result is never wider than either side.
        var grantedAndRequested = RawTypes.Where(requestedTypes.Covers);
        var requestedAndGranted = requestedTypes.Where(RawTypes.Covers);
        return new AccessGrant(grantedAndRequested.Concat(requestedAndGranted), CanWrite, Requirements);
    }

    /// <summary>
    /// Combines grants: every raw type from any of them, writes if any allows them, and every standard any of them
    /// names (more standards only mask more).
    /// </summary>
    /// <param name="grants">The grants to combine; at least one.</param>
    /// <returns>The combined grant.</returns>
    public static AccessGrant Combine(IReadOnlyCollection<AccessGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);
        return new AccessGrant(
            grants.SelectMany(grant => grant.RawTypes),
            grants.Any(grant => grant.CanWrite),
            MaskingRequirements.For(grants.SelectMany(grant => grant.Standards)));
    }

    /// <summary>The same raw types and write permission under a policy's standards, replacing this grant's.</summary>
    /// <param name="standards">The policy's standards; null or empty applies every standard.</param>
    /// <returns>The grant under those standards.</returns>
    internal AccessGrant UnderStandards(IEnumerable<PrivacyStandard>? standards) =>
        new(RawTypes, CanWrite, MaskingRequirements.For(standards));
}
