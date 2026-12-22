using System.Text.RegularExpressions;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises diagnosis codes: ICD-10 (a letter, two characters, then an optional dot and up to four more, as in
/// E11.9 or S72.001A) and ICD-9 (three digits with up to two decimals, as in 250.00, or V and E codes). A diagnosis
/// header over such codes is a strong vote. Values alone only give a weak vote for ICD-10 shapes, and none for ICD-9,
/// since "250.00" could be any number.
/// </summary>
public sealed partial class DiagnosisCodeDetector() : SensitiveDataDetector(
    SensitiveDataType.DiagnosisCode,
    headerKeywords: ["diagnosis", "dx", "icd", "icd9", "icd10", "diag"])
{
    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => SharedByEnough(values, IsDiagnosisCode, out _);

    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, value => Icd10Shape().IsMatch(value.Trim()), "ICD-10 diagnosis codes", VoteStrength.Weak);

    /// <summary>Whether a value is shaped like an ICD-10 or ICD-9 diagnosis code.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for a diagnosis code.</returns>
    public static bool IsDiagnosisCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return Icd10Shape().IsMatch(trimmed) || Icd9Shape().IsMatch(trimmed);
    }

    // ICD-10: a letter, a digit, a digit or letter, then optionally a dot and one to four digits or letters.
    [GeneratedRegex(@"^[A-Z][0-9][0-9A-Z](\.[0-9A-Z]{1,4})?$", RegexOptions.IgnoreCase)]
    private static partial Regex Icd10Shape();

    // ICD-9: three digits (or V plus two, or E plus three), then optionally a dot and one or two digits.
    [GeneratedRegex(@"^(\d{3}|V\d{2}|E\d{3})(\.\d{1,2})?$", RegexOptions.IgnoreCase)]
    private static partial Regex Icd9Shape();
}
