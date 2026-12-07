namespace Masque.Core.Detection;

/// <summary>Recognises web addresses by header words, or by values that are http, https or ftp links or start with "www.".</summary>
public sealed class UrlDetector() : SensitiveDataDetector(
    SensitiveDataType.Url,
    headerKeywords: ["url", "uri", "website", "web", "homepage", "link"])
{
    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, IsUrl, "web addresses", VoteStrength.Strong);

    /// <inheritdoc />
    public override bool MatchesValue(string value) => IsUrl(value);

    /// <summary>Whether a value is a web address.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for an http, https or ftp link, or a value starting with "www.".</returns>
    public static bool IsUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && !trimmed.Contains(' ', StringComparison.Ordinal))
        {
            return true;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFtp);
    }
}
