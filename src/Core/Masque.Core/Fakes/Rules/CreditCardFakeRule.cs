using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Card numbers keep their length and layout and pass the Luhn check a validator runs, but start with 0: no payment
/// network issues cards in that range (the first digit names the industry, and 0 is not a card industry), so a fake
/// can't be a real card.
/// </summary>
public sealed class CreditCardFakeRule() : FakeRule(SensitiveDataType.CreditCard, FakeRuleKind.Stored)
{
    /// <summary>The usual card length, used when a value has no digits to copy the length from.</summary>
    private const int DefaultLength = 16;

    /// <inheritdoc />
    public override string Normalize(string rawValue) => TokenText.KeepDigits(rawValue);

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        var length = Math.Max(TokenText.KeepDigits(rawValue).Length, 2);
        if (length < 12)
        {
            length = DefaultLength;
        }

        var withoutCheckDigit = "0" + TokenText.RandomDigits(random, length - 2);
        return withoutCheckDigit + LuhnCheckDigit(withoutCheckDigit);
    }

    /// <inheritdoc />
    public override string Reshape(string storedFake, string rawValue) => FakeText.ReshapeDigits(storedFake, rawValue) ?? storedFake;

    /// <summary>
    /// The Luhn check digit: from the right, double every second digit (subtracting 9 from results over 9), add all
    /// the digits up, and pick the last digit that makes the total a multiple of 10.
    /// </summary>
    private static char LuhnCheckDigit(string digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[digits.Length - 1 - i] - '0';

            // The check digit will sit to the right of these, so the rightmost one here is in a "doubled" position.
            if (i % 2 == 0)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
        }

        return (char)('0' + ((10 - (sum % 10)) % 10));
    }
}
