using Masque.Core.Detection;

namespace Masque.Core.Tests.Detection;

/// <summary>
/// Pins down columns about a record rather than a person, which outside use showed Masque guessing wrong: group names
/// read as people, an email-frequency code read as email, on/off flags and save times masked as personal data.
/// </summary>
public class RecordColumnTests
{
    private readonly ColumnClassifier _classifier = ColumnClassifier.CreateDefault();

    private SensitiveDataType Classify(string header, params string[] samples) => _classifier.Classify(0, header, samples).Category;

    /// <summary>Record columns get the type that keeps them usable; group names stay masked, but not as people.</summary>
    [Theory]
    [InlineData("GroupName", SensitiveDataType.FreeText, new[] { "Example Company 1 LLC", "Example Company 2 LLC" })]
    [InlineData("ExternalName", SensitiveDataType.FreeText, new[] { "Sample Group 1", "Sample Group 2" })]
    [InlineData("EmailFreq", SensitiveDataType.Code, new string[0])]
    [InlineData("EmailFrequency", SensitiveDataType.Code, new[] { "Daily", "Weekly", "Daily" })]
    [InlineData("IsActive", SensitiveDataType.Code, new[] { "0", "1", "1" })]
    [InlineData("Is_Deleted", SensitiveDataType.Code, new[] { "False", "True", "False" })]
    [InlineData("Active", SensitiveDataType.Code, new[] { "Y", "N", "Y" })]
    [InlineData("CreatedAt", SensitiveDataType.NonPersonalDate, new[] { "2025-03-01 08:15:00", "2025-03-02 09:30:00" })]
    [InlineData("DateModified", SensitiveDataType.NonPersonalDate, new[] { "2025-03-01", "2025-03-02" })]
    [InlineData("LastUpdated", SensitiveDataType.NonPersonalDate, new[] { "2025-03-01", "2025-03-02" })]
    [InlineData("Source", SensitiveDataType.Code, new[] { "Import", "Upload", "Import" })]
    [InlineData("FEIN", SensitiveDataType.Identifier, new[] { "00-0000001", "00-0000002" })]
    [InlineData("Employer EIN", SensitiveDataType.Identifier, new[] { "00-0000001", "00-0000002" })]
    public void Classify_RecordColumn_GetsUsableType(string header, SensitiveDataType expected, string[] samples) =>
        Classify(header, samples).ShouldBe(expected);

    /// <summary>Look-alikes that are about a person, or whose values don't fit, stay masked (fail closed).</summary>
    [Theory]
    [InlineData("IsPregnant", new[] { "0", "1", "0" })]
    [InlineData("Is Diabetic", new[] { "0", "1", "0" })]
    [InlineData("IsActive", new[] { "Pat Smith", "Lee Nguyen" })]
    [InlineData("Active Provider", new string[0])]
    [InlineData("CreatedBy", new[] { "psmith", "lnguyen" })]
    [InlineData("CreatedBy", new string[0])]
    [InlineData("Hire Date Updated", new[] { "2019-03-04", "2020-05-06" })]
    [InlineData("Income Source", new[] { "Disability", "Wages", "Disability" })]
    [InlineData("Referral Source", new string[0])]
    [InlineData("Source", new[] { "Called Pat about the claim", "Lee Nguyen" })]
    [InlineData("EmailType", new[] { "pat@example.com", "lee@example.com" })]
    public void Classify_PersonalLookAlike_StaysMasked(string header, string[] samples) =>
        Classify(header, samples).IsSensitive().ShouldBeTrue();

    /// <summary>An SSN under a tax-number header (a sole owner's) is still treated as an SSN.</summary>
    [Fact]
    public void Classify_EmployerNumberShapedLikeAnSsn_IsStillAnSsn() =>
        Classify("TIN", "123-45-6789", "987-65-4321").ShouldBe(SensitiveDataType.Ssn);
}
