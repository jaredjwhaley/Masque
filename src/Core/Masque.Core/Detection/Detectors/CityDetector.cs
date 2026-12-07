namespace Masque.Core.Detection;

/// <summary>Recognises city or town columns by header words.</summary>
public sealed class CityDetector() : SensitiveDataDetector(
    SensitiveDataType.City,
    headerKeywords: ["city", "town", "municipality"]);
