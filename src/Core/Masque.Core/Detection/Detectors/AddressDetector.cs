namespace Masque.Core.Detection;

/// <summary>
/// Recognises a whole address, or an address column Masque can't narrow to one part, by header words. When a part
/// detector (street, unit, city, county, state, country) also votes, the part wins: see
/// <see cref="ColumnClassifier"/>.
/// </summary>
public sealed class AddressDetector() : SensitiveDataDetector(
    SensitiveDataType.Address,
    headerKeywords: ["address", "addr"]);
