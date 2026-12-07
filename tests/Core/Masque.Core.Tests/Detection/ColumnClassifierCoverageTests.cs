using Masque.Core.Detection;

namespace Masque.Core.Tests.Detection;

/// <summary>
/// Pins down the detection refinements of 2026-12-07: birthday words, Safe Harbor pass-throughs (year, ages under 90),
/// GDPR special categories, new identifier types (card, IP, URL, vehicle), person names from header abbreviations,
/// role words and Census name lists, city names from the Census place list, and how sure each guess is.
/// </summary>
public class ColumnClassifierCoverageTests
{
    private readonly ColumnClassifier _classifier = ColumnClassifier.CreateDefault();

    private ColumnPlan Classify(string header, params string[] samples) => _classifier.Classify(0, header, samples);

    /// <summary>Each header and sample set is classified as the type a careful person would choose.</summary>
    [Theory]
    // Item 5: birthday words
    [InlineData("BDay", new[] { "01/02/1980", "11/30/1975" }, SensitiveDataType.DateOfBirth)]
    // Birth years and diagnoses (2026-12-07, privacy standards)
    [InlineData("Birth Year", new[] { "1980", "1975", "1990" }, SensitiveDataType.BirthYear)]
    [InlineData("YOB", new[] { "1980", "1975" }, SensitiveDataType.BirthYear)]
    [InlineData("DOB", new[] { "01/02/1980", "11/30/1975" }, SensitiveDataType.DateOfBirth)]
    [InlineData("Dx Code", new[] { "E11.9", "I10", "E11.9", "J45.909" }, SensitiveDataType.DiagnosisCode)]
    [InlineData("Primary Diagnosis", new[] { "E11.9", "Z00.00" }, SensitiveDataType.DiagnosisCode)]
    [InlineData("ICD9", new[] { "250.00", "401.9" }, SensitiveDataType.DiagnosisCode)]
    // Item 3: Safe Harbor pass-throughs and categories
    [InlineData("Year", new[] { "2024", "2023", "2024" }, SensitiveDataType.Year)]
    [InlineData("PlanYear", new[] { "2024", "2025" }, SensitiveDataType.Year)]
    [InlineData("Age", new[] { "34", "57", "91" }, SensitiveDataType.Age)]
    [InlineData("Copay", new[] { "$20.00", "$35.00" }, SensitiveDataType.Money)]
    [InlineData("Dept", new[] { "HR", "IT", "HR", "Sales", "IT" }, SensitiveDataType.Code)]
    [InlineData("Language", new[] { "English", "Spanish", "English" }, SensitiveDataType.Code)]
    [InlineData("Race", new[] { "White", "Black", "Asian", "White" }, SensitiveDataType.SpecialCategory)]
    [InlineData("Religion", new[] { "Catholic", "None", "Catholic" }, SensitiveDataType.SpecialCategory)]
    // Item 2: new identifier types
    [InlineData("Card", new[] { "4111 1111 1111 1111", "5500 0000 0000 0004" }, SensitiveDataType.CreditCard)]
    [InlineData("Col4", new[] { "4111111111111111", "5500-0000-0000-0004" }, SensitiveDataType.CreditCard)]
    [InlineData("IP Address", new[] { "192.168.1.10", "10.0.0.5" }, SensitiveDataType.IpAddress)]
    [InlineData("Col5", new[] { "192.168.1.10", "2001:db8::1" }, SensitiveDataType.IpAddress)]
    [InlineData("Website", new[] { "https://example.com/pat", "www.example.org" }, SensitiveDataType.Url)]
    [InlineData("VIN", new[] { "1HGCM82633A004352", "1FTFW1ET9DFC10312" }, SensitiveDataType.VehicleId)]
    [InlineData("Col6", new[] { "1HGCM82633A004352", "1FTFW1ET9DFC10312" }, SensitiveDataType.VehicleId)]
    [InlineData("License Plate", new[] { "ABC1234", "XYZ987" }, SensitiveDataType.VehicleId)]
    [InlineData("License", new[] { "D1234567", "D2345678" }, SensitiveDataType.Identifier)]
    [InlineData("Serial", new[] { "SN-0042-AX", "SN-0043-AX" }, SensitiveDataType.Identifier)]
    [InlineData("Claim #", new[] { "CLM00012345", "CLM00023456" }, SensitiveDataType.Identifier)]
    [InlineData("Created By", new[] { "psmith", "lnguyen", "psmith" }, SensitiveDataType.Identifier)]
    // Item 1: names
    [InlineData("Pat Last Nm", new[] { "Smith", "Nguyen" }, SensitiveDataType.Name)]
    [InlineData("Emp First", new[] { "Pat", "Lee" }, SensitiveDataType.Name)]
    [InlineData("MI", new[] { "A", "B", "J" }, SensitiveDataType.Name)]
    [InlineData("Guarantor", new[] { "Pat Smith", "Lee Nguyen" }, SensitiveDataType.Name)]
    [InlineData("Physician", new[] { "Pat Smith MD", "Lee Nguyen DO" }, SensitiveDataType.Name)]
    [InlineData("Provider", new[] { "Dr. Pat Smith", "Dr. Lee Nguyen" }, SensitiveDataType.Name)]
    [InlineData("Col5", new[] { "Pat Smith", "Lee Nguyen", "Sam Garcia", "Jordan Lee" }, SensitiveDataType.Name)]
    [InlineData("Col7", new[] { "Smith, Pat", "Nguyen, Lee" }, SensitiveDataType.Name)]
    [InlineData("Type", new[] { "Pat", "Lee", "Pat", "Sam", "Lee" }, SensitiveDataType.Name)]
    [InlineData("Provider", new[] { "1234567893", "1245319599" }, SensitiveDataType.Identifier)]
    [InlineData("ContactPhone", new[] { "214-555-0101", "972-555-0199" }, SensitiveDataType.Phone)]
    [InlineData("LastVisit", new[] { "2024-02-01", "2024-02-15" }, SensitiveDataType.Date)]
    // Item 4: places
    [InlineData("Col8", new[] { "Dallas", "Austin", "Tulsa", "Plano" }, SensitiveDataType.City)]
    [InlineData("Site", new[] { "Dallas", "Austin", "Dallas" }, SensitiveDataType.City)]
    [InlineData("CNTY", new[] { "Dallas", "Travis" }, SensitiveDataType.County)]
    public void Classify_KnownColumn_UsesExpectedType(string header, string[] samples, SensitiveDataType expected)
    {
        Classify(header, samples).Category.ShouldBe(expected);
    }

    /// <summary>ICD-10 and ICD-9 codes are diagnosis codes; names and plain words are not.</summary>
    [Theory]
    [InlineData("E11.9", true)]
    [InlineData("I10", true)]
    [InlineData("J45.909", true)]
    [InlineData("U07.1", true)]
    [InlineData("S72.001A", true)]
    [InlineData("250.00", true)]
    [InlineData("V70.0", true)]
    [InlineData("Pat", false)]
    [InlineData("E11.99999", false)]
    [InlineData("", false)]
    public void IsDiagnosisCode_RecognizesIcdCodes(string value, bool expected)
    {
        DiagnosisCodeDetector.IsDiagnosisCode(value).ShouldBe(expected);
    }

    /// <summary>A "Dx Code" header is a diagnosis code with nothing to doubt, not a code-versus-diagnosis tie.</summary>
    [Fact]
    public void Classify_DiagnosisHeader_IsHighConfidence()
    {
        Classify("Dx Code", "E11.9", "I10", "E11.9").Confidence.ShouldBe(DetectionConfidence.High);
    }

    /// <summary>
    /// Columns that pass through raw (year, state, country) must have every value fit, or one stray value leaks.
    /// </summary>
    [Theory]
    [InlineData("Year", new[] { "2024", "2023", "Pat Smith" })]
    [InlineData("State", new[] { "TX", "OK", "TX", "123 Main St" })]
    [InlineData("Country", new[] { "Canada", "Mexico", "Canada", "Pat Smith" })]
    public void Classify_PassThroughColumnWithOneStrayValue_IsMasked(string header, string[] samples)
    {
        Classify(header, samples).Category.IsSensitive().ShouldBeTrue();
    }

    /// <summary>Header words like Race and Religion still win over a Code vote: GDPR special categories stay masked.</summary>
    [Fact]
    public void Classify_RaceCode_IsSpecialCategory()
    {
        Classify("RaceCode", "W", "B", "W").Category.ShouldBe(SensitiveDataType.SpecialCategory);
    }

    /// <summary>One uncontested strong vote is high confidence.</summary>
    [Fact]
    public void Classify_UncontestedHeaderAndValues_IsHighConfidence()
    {
        Classify("SSN", "123-45-6789").Confidence.ShouldBe(DetectionConfidence.High);
    }

    /// <summary>Two strong votes for different types disagree, so the guess is only medium confidence.</summary>
    [Fact]
    public void Classify_StrongVotesDisagree_IsMediumConfidence()
    {
        Classify("Phone", "123-45-6789").Confidence.ShouldBe(DetectionConfidence.Medium);
    }

    /// <summary>A guess from weak evidence alone, or the free-text fallback, is low confidence: a person should check.</summary>
    [Theory]
    [InlineData("Col5", new[] { "Pat Smith", "Lee Nguyen" })]
    [InlineData("Notes", new[] { "called on Tuesday" })]
    public void Classify_WeakOrNoEvidence_IsLowConfidence(string header, string[] samples)
    {
        Classify(header, samples).Confidence.ShouldBe(DetectionConfidence.Low);
    }
}
