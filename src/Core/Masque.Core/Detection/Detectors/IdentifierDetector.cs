using System.Text.RegularExpressions;

namespace Masque.Core.Detection;

/// <summary>
/// Recognises record, account, member, employee, license, serial and user identifiers by header words, and any header
/// with a <c>#</c> ("Claim #"). Plain numbers are only a weak hint, used when nothing more specific votes, and are too
/// common to flag one value at a time.
/// </summary>
public sealed partial class IdentifierDetector() : SensitiveDataDetector(
    SensitiveDataType.Identifier,
    headerKeywords:
    [
        "id", "ids", "identifier", "number", "num", "no", "acct", "account", "mrn", "npi", "license", "licence", "lic",
        "serial", "badge", "certificate", "cert", "username", "userid", "login", "createdby", "modifiedby", "updatedby",
        "device", "ein", "fein", "tin",
    ])
{
    /// <inheritdoc />
    public override ColumnVote? CheckHeader(string header)
    {
        // HeaderText.Normalize drops punctuation, so "Claim #" would lose its "#"; check the raw header first.
        if (header is not null && header.Contains('#', StringComparison.Ordinal))
        {
            return new ColumnVote(Type, VoteStrength.Strong, $"header \"{header}\" is a number (#)");
        }

        return base.CheckHeader(header!);
    }

    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, NumberShape(), "numbers", VoteStrength.Weak);

    [GeneratedRegex(@"^-?[\d,]*\.?\d+$")]
    private static partial Regex NumberShape();
}
