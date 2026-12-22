namespace Masque.Core;

/// <summary>
/// The kinds of data Masque recognises. A column's type picks the rule that de-identifies its values, and policies
/// name types to say what a caller may see raw. Some types belong to a group (see
/// <see cref="SensitiveDataTypes.GroupOf"/>), so a policy can grant the whole group by its name.
/// </summary>
/// <remarks>
/// Configs, policies and the vault store these by name, never by number, so new members can go anywhere in the list.
/// Never rename a member: saved configs, policies and vault rows would stop matching it.
/// </remarks>
public enum SensitiveDataType
{
    /// <summary>Not sensitive; passed through unchanged. Only assigned when a person or saved config says so.</summary>
    Safe,

    /// <summary>A person's name.</summary>
    Name,

    /// <summary>US Social Security number.</summary>
    Ssn,

    /// <summary>Date of birth.</summary>
    DateOfBirth,

    /// <summary>Any other date tied to a person (hire, admission, service).</summary>
    Date,

    /// <summary>
    /// A whole address in one column, or an address part Masque can't tell apart. Also the name of the address group:
    /// granting <c>Address</c> in a policy grants every part below.
    /// </summary>
    Address,

    /// <summary>House number and street (address line 1). Part of the <see cref="Address"/> group.</summary>
    StreetAddress,

    /// <summary>Apartment, suite or other unit (address line 2). Part of the <see cref="Address"/> group.</summary>
    AddressUnit,

    /// <summary>City or town. Part of the <see cref="Address"/> group.</summary>
    City,

    /// <summary>County, parish or borough. Part of the <see cref="Address"/> group.</summary>
    County,

    /// <summary>
    /// US state or territory. Part of the <see cref="Address"/> group, but passed through: HIPAA Safe Harbor only
    /// requires removing geographic units smaller than a state.
    /// </summary>
    State,

    /// <summary>Country. Part of the <see cref="Address"/> group, and passed through for the same reason as <see cref="State"/>.</summary>
    Country,

    /// <summary>
    /// US ZIP code. Part of the <see cref="Address"/> group: a caller granted Address already sees street and city, a
    /// more precise location than the ZIP. When not granted it keeps its own Safe Harbor rule (first three digits).
    /// </summary>
    Zip,

    /// <summary>Email address.</summary>
    Email,

    /// <summary>Phone or fax number.</summary>
    Phone,

    /// <summary>Record, account, member, employee, license, serial or user identifier.</summary>
    Identifier,

    /// <summary>Payment card number (recognised by the Luhn check digit). Account numbers under HIPAA; PCI data.</summary>
    CreditCard,

    /// <summary>IP address (v4 or v6). A Safe Harbor identifier.</summary>
    IpAddress,

    /// <summary>Web address (URL). A Safe Harbor identifier.</summary>
    Url,

    /// <summary>Vehicle identifier: VIN (recognised by its check digit) or license plate. A Safe Harbor identifier.</summary>
    VehicleId,

    /// <summary>
    /// A person's age. Safe Harbor lets ages up to 89 stay and groups 90 and over as "90+", so unless a policy shows
    /// ages raw they are reduced, not tokenized.
    /// </summary>
    Age,

    /// <summary>
    /// A year on its own (plan year, fiscal year). Not sensitive: Safe Harbor keeps years. A year of birth is a
    /// <see cref="BirthYear"/> instead, since it can reveal an age over 89.
    /// </summary>
    Year,

    /// <summary>
    /// A date about a business event rather than a person: a pay date, a pay period's start or end, a run or
    /// processing date. Not sensitive: Safe Harbor removes only dates directly related to an individual. Dates about a
    /// person (hire, termination, service, admission) are <see cref="Date"/>, and a birth date is
    /// <see cref="DateOfBirth"/>.
    /// </summary>
    NonPersonalDate,

    /// <summary>
    /// A year of birth on its own. Safe Harbor keeps it unless it points to an age over 89; those years are grouped
    /// ("1936 or earlier"), the same way <see cref="Age"/> groups ages as "90+".
    /// </summary>
    BirthYear,

    /// <summary>
    /// A diagnosis code (ICD-10 or ICD-9). Not one of HIPAA's 18 identifiers, so HIPAA lets it stay; GDPR treats health
    /// data as a special category (Art. 9), so it is masked when GDPR applies.
    /// </summary>
    DiagnosisCode,

    /// <summary>
    /// GDPR special category data (Art. 9): race or ethnic origin, religion, political opinion, union membership,
    /// sexual orientation. Not a HIPAA identifier, so HIPAA lets it stay; masked when GDPR applies.
    /// </summary>
    SpecialCategory,

    /// <summary>Monetary amount, hours or rate; passed through so calculations still reproduce.</summary>
    Money,

    /// <summary>Non-identifying code such as a status or pay-frequency code; passed through.</summary>
    Code,

    /// <summary>Free text that may contain anything, such as a notes field.</summary>
    FreeText,
}

/// <summary>Helpers for <see cref="SensitiveDataType"/>.</summary>
public static class SensitiveDataTypes
{
    /// <summary>
    /// Whether at least one known privacy standard requires values of this type masked or generalized: the strictest
    /// reading, used where no caller's standards are known (detection reports, token look-ups). What a given caller
    /// sees depends on the standards in their policy; see <see cref="Policy.AccessGrant.Shows"/>.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns><see langword="true"/> for every type masked under <see cref="Policy.MaskingRequirements.Strictest"/>.</returns>
    public static bool IsSensitive(this SensitiveDataType type) => Policy.MaskingRequirements.Strictest.Masks(type);

    /// <summary>
    /// The group a type belongs to, or the type itself when it stands alone. Groups exist for policies: people grant
    /// "Address", while columns are classified and tokenized by their part.
    /// </summary>
    /// <param name="type">The type to look up.</param>
    /// <returns><see cref="SensitiveDataType.Address"/> for an address part; otherwise <paramref name="type"/>.</returns>
    public static SensitiveDataType GroupOf(this SensitiveDataType type) => type switch
    {
        SensitiveDataType.StreetAddress or SensitiveDataType.AddressUnit or SensitiveDataType.City
            or SensitiveDataType.County or SensitiveDataType.State or SensitiveDataType.Country
            or SensitiveDataType.Zip => SensitiveDataType.Address,
        _ => type,
    };

    /// <summary>
    /// Whether a set of types covers this one: it names the type itself, or the group the type belongs to.
    /// </summary>
    /// <param name="types">The types granted or requested.</param>
    /// <param name="type">The type to check.</param>
    /// <returns><see langword="true"/> when <paramref name="types"/> includes the type or its group.</returns>
    public static bool Covers(this IReadOnlySet<SensitiveDataType> types, SensitiveDataType type)
    {
        ArgumentNullException.ThrowIfNull(types);
        return types.Contains(type) || types.Contains(type.GroupOf());
    }
}
