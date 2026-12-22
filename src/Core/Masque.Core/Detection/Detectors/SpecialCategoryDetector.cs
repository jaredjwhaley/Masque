namespace Masque.Core.Detection;

/// <summary>
/// Recognises GDPR special category columns (Art. 9) by header words: race and ethnicity, religion, political opinion,
/// union membership, sexual orientation. Their values often look like codes (W, B), so this type outranks
/// <see cref="CodeDetector"/> and keeps them masked.
/// </summary>
public sealed class SpecialCategoryDetector() : SensitiveDataDetector(
    SensitiveDataType.SpecialCategory,
    headerKeywords: ["race", "ethnicity", "ethnic", "religion", "religious", "political", "orientation", "unionmember"]);
