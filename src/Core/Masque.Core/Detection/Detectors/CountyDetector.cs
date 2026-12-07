namespace Masque.Core.Detection;

/// <summary>Recognises county columns by header words, including the parishes and boroughs some states use instead.</summary>
public sealed class CountyDetector() : SensitiveDataDetector(
    SensitiveDataType.County,
    headerKeywords: ["county", "parish", "borough", "cnty"]);
