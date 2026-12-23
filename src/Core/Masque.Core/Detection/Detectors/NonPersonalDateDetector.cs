namespace Masque.Core.Detection;

/// <summary>
/// Recognises dates about a business event or a record rather than a person (pay date, pay period, run date, when a
/// row was created or updated) by
/// header words. Every value must be a date, or the column fails closed. Words that tie a date to a person (hire,
/// termination, birth, service) cancel the match, so those dates stay masked as <see cref="SensitiveDataType.Date"/>.
/// </summary>
/// <remarks>
/// The classifier treats this type as a refinement of <see cref="SensitiveDataType.Date"/>: when both vote, the plain
/// Date vote (from the word "date" or the value shape) is dropped, the same way an address part beats the word
/// "address". Without that, "most sensitive wins" would always pick Date.
/// </remarks>
public sealed class NonPersonalDateDetector() : SensitiveDataDetector(
    SensitiveDataType.NonPersonalDate,
    // Words of four letters or fewer match whole words only ("pay", "run"); longer ones match inside the header.
    headerKeywords: ["pay", "check", "period", "payroll", "run", "process", "posting", "batch", "weekending", "week",
        "created", "updated", "modified"],
    headerExclusions:
    [
        "hire", "termin", "birth", "dob", "service", "admit", "admission", "discharg", "death", "visit", "effective",
        "leave", "seniority", "rehire",
    ])
{
    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => AllValuesMatch(values, DateDetector.IsDate);
}
