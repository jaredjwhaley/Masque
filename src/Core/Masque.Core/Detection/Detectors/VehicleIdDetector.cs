namespace Masque.Core.Detection;

/// <summary>
/// Recognises vehicle identifiers: license plates by header words, and VINs by header words or by their shape and
/// check digit (17 characters, no I, O or Q, ninth character computed from the rest).
/// </summary>
public sealed class VehicleIdDetector() : SensitiveDataDetector(
    SensitiveDataType.VehicleId,
    headerKeywords: ["vin", "vehicle", "plate", "licenseplate"])
{
    private const int VinLength = 17;
    private const int CheckDigitIndex = 8;

    /// <summary>Weight of each VIN position in the check-digit sum (ISO 3779 / 49 CFR 565).</summary>
    private static readonly int[] PositionWeights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];

    /// <inheritdoc />
    public override ColumnVote? CheckValues(IReadOnlyList<string> values) =>
        VoteIfShared(values, IsVin, "VINs (check digit)", VoteStrength.Strong);

    /// <inheritdoc />
    public override bool MatchesValue(string value) => IsVin(value);

    /// <summary>Whether a value is a VIN with a correct check digit.</summary>
    /// <param name="value">One value.</param>
    /// <returns><see langword="true"/> for a valid VIN.</returns>
    public static bool IsVin(string? value)
    {
        if (value is null)
        {
            return false;
        }

        var vin = value.Trim().ToUpperInvariant();
        if (vin.Length != VinLength)
        {
            return false;
        }

        // Each character becomes a number (digits as themselves, letters by a fixed table), is multiplied by its
        // position's weight, and the sum modulo 11 is the check digit, with 10 written as "X".
        var sum = 0;
        for (var index = 0; index < VinLength; index++)
        {
            var characterValue = Transliterate(vin[index]);
            if (characterValue < 0)
            {
                return false;
            }

            sum += characterValue * PositionWeights[index];
        }

        var remainder = sum % 11;
        var expectedCheck = remainder == 10 ? 'X' : (char)('0' + remainder);
        return vin[CheckDigitIndex] == expectedCheck;
    }

    /// <summary>The VIN letter table: A-H = 1-8, J-N = 1-5, P = 7, R = 9, S-Z = 2-9. I, O and Q are never used (-1).</summary>
    private static int Transliterate(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'A' and <= 'H' => character - 'A' + 1,
        >= 'J' and <= 'N' => character - 'J' + 1,
        'P' => 7,
        'R' => 9,
        >= 'S' and <= 'Z' => character - 'S' + 2,
        _ => -1,
    };
}
