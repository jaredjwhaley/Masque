namespace Masque.Core.Detection;

/// <summary>
/// Recognises person names by header words; organisation, product and place names (CityName, StateName) are excluded.
/// </summary>
public sealed class NameDetector() : SensitiveDataDetector(
    SensitiveDataType.Name,
    headerKeywords: ["name", "firstname", "lastname", "middlename", "fullname", "surname", "fname", "lname"],
    headerExclusions:
    [
        "company", "employer", "business", "file", "plan", "product", "department", "dept", "client", "vendor",
        "street", "city", "town", "county", "state", "country",
    ]);
