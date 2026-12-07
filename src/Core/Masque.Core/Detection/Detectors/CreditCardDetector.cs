namespace Masque.Core.Detection;

/// <summary>
/// Recognises payment card numbers: 13 to 19 digits (spaces and dashes allowed) that pass the Luhn check. A card
/// header over values that aren't card numbers ("Visa") is left to other detectors.
/// </summary>
public sealed class CreditCardDetector() : SensitiveDataDetector(
    SensitiveDataType.CreditCard,
    headerKeywords: ["card", "creditcard", "cardnumber", "ccnum", "ccnumber"])
{
    private const int MinimumDigits = 13;
    private const int MaximumDigits = 19;

    /// <inheritdoc />
    public override bool ValuesAllow(IReadOnlyList<string> values) => SharedByEnough(values, IsCardNumber, out _);

    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, IsCardNumber, "card numbers (Luhn check)", VoteStrength.Strong);

    /// <inheritdoc />
    public override bool MatchesValue(string value) => IsCardNumber(value);

    /// <summary>Whether a value is a card number: 13 to 19 digits, optional spaces or dashes, valid Luhn check digit.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for a card number.</returns>
    public static bool IsCardNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var digits = value.Trim().Where(c => c is not (' ' or '-')).ToArray();
        return digits.Length is >= MinimumDigits and <= MaximumDigits && digits.All(char.IsAsciiDigit) && PassesLuhn(digits);
    }

    /// <summary>
    /// The Luhn check: from the rightmost digit, double every second digit (subtracting 9 when the double is over 9),
    /// add everything up, and the total must end in 0. Card issuers choose the last digit to make this true, so a
    /// random 16-digit number passes only one time in ten.
    /// </summary>
    private static bool PassesLuhn(char[] digits)
    {
        var total = 0;
        for (var position = 0; position < digits.Length; position++)
        {
            var digit = digits[digits.Length - 1 - position] - '0';
            if (position % 2 == 1)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            total += digit;
        }

        return total % 10 == 0;
    }
}
