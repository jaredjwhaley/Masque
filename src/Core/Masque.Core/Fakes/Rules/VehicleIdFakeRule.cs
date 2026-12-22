namespace Masque.Core.Fakes.Rules;

/// <summary>
/// A 17-character VIN becomes another with a valid check digit (position 9), starting with 0: the first character
/// names the region of manufacture and 0 is assigned to none, so a fake can't be a real vehicle. Anything else in a
/// vehicle column (a license plate) keeps its shape like an identifier.
/// </summary>
public sealed class VehicleIdFakeRule() : FakeRule(SensitiveDataType.VehicleId, FakeRuleKind.Stored)
{
    /// <summary>Characters a VIN may hold: digits and capitals other than I, O and Q.</summary>
    private const string VinCharacters = "0123456789ABCDEFGHJKLMNPRSTUVWXYZ";

    /// <summary>Each character's number for the check digit, by position in this string (the 10s place is dropped).</summary>
    private const string Transliteration = "0123456789.ABCDEFGH..JKLMN.P.R..STUVWXYZ";

    private const int VinLength = 17;
    private const int CheckDigitPosition = 8;
    private static readonly int[] PositionWeights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];

    private readonly IdentifierFakeRule _plateRule = new();

    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt)
    {
        if (rawValue.Trim().Length != VinLength)
        {
            return _plateRule.CreateFake(rawValue, random, attempt);
        }

        var characters = new char[VinLength];
        characters[0] = '0';
        for (var i = 1; i < VinLength; i++)
        {
            characters[i] = VinCharacters[random.Next(VinCharacters.Length)];
        }

        characters[CheckDigitPosition] = CheckDigit(characters);
        return new string(characters);
    }

    /// <summary>The weighted sum of the characters' numbers, divided by 11: the remainder is the digit, 10 is X.</summary>
    private static char CheckDigit(char[] characters)
    {
        var sum = 0;
        for (var i = 0; i < VinLength; i++)
        {
            var character = characters[i];
            var value = char.IsAsciiDigit(character) ? character - '0' : Transliteration.IndexOf(character, StringComparison.Ordinal) % 10;
            sum += value * PositionWeights[i];
        }

        var remainder = sum % 11;
        return remainder == 10 ? 'X' : (char)('0' + remainder);
    }
}
