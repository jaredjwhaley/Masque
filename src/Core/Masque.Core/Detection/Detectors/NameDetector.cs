namespace Masque.Core.Detection;

/// <summary>
/// Recognises person names three ways:
/// <list type="bullet">
/// <item>Name words in the header, including abbreviations (Nm, MI, First, Last): a strong vote. Organisation, place
/// and date-like headers (CompanyName, CityName, LastVisit) are excluded.</item>
/// <item>Words for a person's role (Guarantor, Spouse, Physician): a weak vote, so a stronger signal such as phone
/// values under "ContactPhone" still wins.</item>
/// <item>Values that read like names by the Census name lists (<see cref="PersonNames"/>): a weak vote.</item>
/// </list>
/// Columns whose values are mostly free of letters (numbers, codes like 1001) are left to other detectors.
/// </summary>
public sealed class NameDetector() : SensitiveDataDetector(
    SensitiveDataType.Name,
    headerKeywords:
    [
        "name", "firstname", "lastname", "middlename", "fullname", "surname", "fname", "lname", "nm", "first", "last",
        "middle", "maiden", "given", "mi",
    ],
    headerExclusions:
    [
        "company", "employer", "business", "file", "plan", "product", "department", "dept", "client", "vendor",
        "street", "city", "town", "county", "state", "country", "group", "external",
        // First/Last also start dates and events: LastVisit, FirstDay, LastPayDate, LastLogin, LastUpdated.
        "date", "dt", "visit", "time", "day", "login", "update", "modified", "payment", "pay",
    ])
{
    /// <summary>Header words that name a person's role rather than a name field.</summary>
    private static readonly string[] RoleWords =
    [
        "guarantor", "beneficiary", "spouse", "contact", "provider", "physician", "doctor", "supervisor", "manager",
        "guardian", "subscriber", "insured", "dependent", "parent", "mother", "father", "attending", "referring",
        "nurse", "caregiver", "employee", "patient", "member",
    ];

    /// <summary>Words that, beside a role word, mean the column is about that person's record, not their name.</summary>
    private static readonly string[] RoleRecordWords = ["id", "number", "num", "no", "code", "type", "status", "count"];

    /// <inheritdoc />
    public override ColumnVote? CheckHeader(string header)
    {
        var nameVote = base.CheckHeader(header);
        if (nameVote is not null)
        {
            return nameVote;
        }

        return HeaderContainsAny(header, RoleWords) && !HeaderContainsAny(header, RoleRecordWords)
            ? new ColumnVote(Type, VoteStrength.Weak, $"header \"{header}\" names a person's role")
            : null;
    }

    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, PersonNames.IsPersonName, "person names", VoteStrength.Weak);

    /// <summary>Names contain letters; a column of mostly letter-free values (1001, 2024-01-01) is not a name column.</summary>
    public override bool ValuesAllow(IReadOnlyList<string> values) =>
        SharedByEnough(values, value => value.Any(char.IsLetter), out _);
}
