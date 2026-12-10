using System.Globalization;
using Masque.Core.Rules;

namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Phone numbers become <c>NXX-555-01XX</c>: 555-0100 to 555-0199 is reserved for fictional use in every North
/// American area code, so the number can't ring anyone, while the area code (first digit 2-9, second never 9, never an
/// N11 service code) passes a validator. Each spelling keeps its layout, including a leading country code 1.
/// </summary>
public sealed class PhoneFakeRule() : FakeRule(SensitiveDataType.Phone, FakeRuleKind.Stored)
{
    /// <summary>Ten digits: area code, exchange and line number.</summary>
    private const int NationalNumberLength = 10;

    /// <inheritdoc />
    public override string Normalize(string rawValue)
    {
        var digits = TokenText.KeepDigits(rawValue);

        // "1 214 867 5309" and "214-867-5309" are the same number.
        return digits.Length == NationalNumberLength + 1 && digits[0] == '1' ? digits[1..] : digits;
    }

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        $"{CreateAreaCode(random)}-555-01{TokenText.RandomDigits(random, 2)}";

    /// <inheritdoc />
    public override string Reshape(string storedFake, string rawValue)
    {
        var fakeDigits = TokenText.KeepDigits(storedFake);
        var rawDigitCount = TokenText.KeepDigits(rawValue).Length;

        // A real value written with the country code keeps it: the fake's digits are put after the "1".
        var digitsToPlace = rawDigitCount == NationalNumberLength + 1 ? "1" + fakeDigits : fakeDigits;
        return FakeText.ReshapeDigits(digitsToPlace, rawValue) ?? storedFake;
    }

    /// <summary>An area code a validator accepts: first digit 2-9, second 0-8, and not an N11 code such as 911.</summary>
    private static string CreateAreaCode(IRandomSource random)
    {
        while (true)
        {
            var first = 2 + random.Next(8);
            var second = random.Next(9);
            var third = random.Next(10);
            if (second != 1 || third != 1)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{first}{second}{third}");
            }
        }
    }
}
