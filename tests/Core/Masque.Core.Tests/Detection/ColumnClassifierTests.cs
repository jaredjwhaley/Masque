using Masque.Core.Detection;

namespace Masque.Core.Tests.Detection;

public class ColumnClassifierTests
{
    private readonly ColumnClassifier _classifier = ColumnClassifier.CreateDefault();

    private ColumnPlan Classify(string header, params string[] samples) => _classifier.Classify(0, header, samples);

    [Fact]
    public void Classify_HeaderAndValuesAgree_UsesThatCategory()
    {
        Classify("SSN", "123-45-6789").Category.ShouldBe(SensitiveDataType.Ssn);
    }

    [Fact]
    public void Classify_UnknownHeaderButShapedValues_UsesTheValues()
    {
        Classify("Col7", "pat@example.com", "lee@example.org").Category.ShouldBe(SensitiveDataType.Email);
    }

    [Fact]
    public void Classify_NothingKnown_FailsClosedToFreeText()
    {
        Classify("Notes", "called on Tuesday", "left a message").Category.ShouldBe(SensitiveDataType.FreeText);
    }

    [Fact]
    public void Classify_StrongVotesConflict_MostSensitiveWins()
    {
        Classify("Phone", "123-45-6789").Category.ShouldBe(SensitiveDataType.Ssn);
    }

    [Fact]
    public void Classify_ZipHeaderWithPlainNumbers_StaysZip()
    {
        // The weak "numbers look like an identifier" vote must not override a specific header.
        Classify("ZIP", "75201", "10001").Category.ShouldBe(SensitiveDataType.Zip);
    }

    [Fact]
    public void Classify_MoneyHeaderWithNumbers_PassesThrough()
    {
        Classify("GrossPay", "1,234.56", "980.00").Category.ShouldBe(SensitiveDataType.Money);
    }

    [Fact]
    public void Classify_MoneyHeaderWithNonNumbers_IsMasked()
    {
        // The values are person names, so the name lists now catch them; before those lists this fell to FreeText.
        Classify("Rate", "Pat Smith", "Lee Kim").Category.ShouldBe(SensitiveDataType.Name);
        Classify("Rate", "pending review", "see notes").Category.ShouldBe(SensitiveDataType.FreeText);
    }

    [Fact]
    public void Classify_CodeHeaderWithLongText_IsMasked()
    {
        Classify("Status", "Spoke with the employee about their surgery next week").Category.ShouldBe(SensitiveDataType.FreeText);
    }

    [Fact]
    public void Classify_NumbersWithNoHeaderHint_AreIdentifiers()
    {
        Classify("Field_12", "1001", "1002").Category.ShouldBe(SensitiveDataType.Identifier);
    }

    /// <summary>
    /// Code columns pass through raw, so a code header over values that look like addresses, unit numbers or names must
    /// fail closed. Before this fix any short, low-variety sample passed as codes.
    /// </summary>
    [Theory]
    [InlineData("Status", new[] { "123 Main St", "9 Elm Ave", "123 Main St" })]
    [InlineData("Type", new[] { "Apt 4B", "Ste 200", "Apt 4B" })]
    [InlineData("Status", new[] { "Pat Smith", "Lee Kim" })]
    [InlineData("Category", new[] { "Pat", "Lee", "Sam" })]
    [InlineData("Status", new[] { "Active" })]
    public void Classify_CodeHeaderWithValuesThatDoNotRepeatOrLookLikePlaces_IsMasked(string header, string[] samples)
    {
        Classify(header, samples).Category.IsSensitive().ShouldBeTrue();
    }

    /// <summary>One- and two-character codes are too short to identify anyone, so they pass without repeating.</summary>
    [Fact]
    public void Classify_CodeHeaderWithVeryShortCodes_IsCode()
    {
        Classify("Status", "A", "T").Category.ShouldBe(SensitiveDataType.Code);
    }

    /// <summary>Real codes repeat across rows, so a short sample of repeating statuses still passes through.</summary>
    [Fact]
    public void Classify_CodeHeaderWithRepeatingCodes_IsCode()
    {
        Classify("Status", "Active", "Inactive", "Active", "Pending Review", "Pending Review").Category.ShouldBe(SensitiveDataType.Code);
    }

    /// <summary>A single value is checked by shape only: short, no email text, no digits mixed with spaces.</summary>
    [Theory]
    [InlineData("BW", true)]
    [InlineData("Full-time", true)]
    [InlineData("W2", true)]
    [InlineData("123 Main St", false)]
    [InlineData("Apt 4B", false)]
    [InlineData("pat@example.com", false)]
    [InlineData("This value is far too long to be a code", false)]
    public void IsCodeValue_ChecksOneValuesShape(string value, bool expected)
    {
        CodeDetector.IsCodeValue(value).ShouldBe(expected);
    }

    /// <summary>A state header over real state names and abbreviations is a State column, which passes through.</summary>
    [Fact]
    public void Classify_StateHeaderWithStates_IsState()
    {
        Classify("State", "TX", "CA", "New York").Category.ShouldBe(SensitiveDataType.State);
    }

    /// <summary>A "state" that holds workflow states (Open, Closed) is a status code, not a place.</summary>
    [Fact]
    public void Classify_StateHeaderWithStatusValues_IsCode()
    {
        Classify("State", "Open", "Closed", "Open").Category.ShouldBe(SensitiveDataType.Code);
    }

    /// <summary>With no header hint, a column of state abbreviations is still recognised as State.</summary>
    [Fact]
    public void Classify_StateValuesWithoutHeader_IsState()
    {
        Classify("Col4", "TX", "OK", "NM", "TX").Category.ShouldBe(SensitiveDataType.State);
    }

    /// <summary>A country header over country names and codes is a Country column, which passes through.</summary>
    [Fact]
    public void Classify_CountryHeaderWithCountries_IsCountry()
    {
        Classify("Country", "United States", "Canada", "MX").Category.ShouldBe(SensitiveDataType.Country);
    }

    /// <summary>A country header over values that aren't countries must not pass them through raw (fail closed).</summary>
    [Fact]
    public void Classify_CountryHeaderWithOtherValues_IsMasked()
    {
        Classify("Country", "Pat Smith", "Lee Kim").Category.IsSensitive().ShouldBeTrue();
    }

    /// <summary>A specific part beats the general Address word in the same header.</summary>
    [Theory]
    [InlineData("AddressCity", "Dallas", SensitiveDataType.City)]
    [InlineData("AddressState", "TX", SensitiveDataType.State)]
    [InlineData("AddressZip", "75201", SensitiveDataType.Zip)]
    public void Classify_AddressPartHeader_UsesThePart(string header, string sample, SensitiveDataType expected)
    {
        Classify(header, sample).Category.ShouldBe(expected);
    }

    /// <summary>With no header hint, unit values (USPS secondary unit designators) are recognised as AddressUnit.</summary>
    [Fact]
    public void Classify_UnitValuesWithoutHeader_IsAddressUnit()
    {
        Classify("Col3", "Apt 4B", "Ste 200", "#12", "Unit 7").Category.ShouldBe(SensitiveDataType.AddressUnit);
    }

    /// <summary>With no header hint, house-number-and-street values are recognised as StreetAddress.</summary>
    [Fact]
    public void Classify_StreetValuesWithoutHeader_IsStreetAddress()
    {
        Classify("Col2", "123 Main St", "9 Elm Avenue", "4500 W Park Blvd.").Category.ShouldBe(SensitiveDataType.StreetAddress);
    }

    /// <summary>The yes/no question: sensitive types say yes, pass-through types say no, unknown fails closed to yes.</summary>
    [Theory]
    [InlineData("SSN", "123-45-6789", true)]
    [InlineData("GrossPay", "1,234.56", false)]
    [InlineData("Status", "A", false)]
    [InlineData("Notes", "called on Tuesday", true)]
    public void ContainsSensitiveData_AnswersPerColumn(string header, string sample, bool expected)
    {
        _classifier.ContainsSensitiveData(header, [sample]).ShouldBe(expected);
    }

    /// <summary>One value on its own is flagged when its shape is distinctive (SSN, email, phone, date).</summary>
    [Theory]
    [InlineData("123-45-6789", true)]
    [InlineData("pat@example.com", true)]
    [InlineData("A", false)]
    [InlineData(null, false)]
    public void LooksLikeSensitiveValue_ByShape(string? value, bool expected)
    {
        _classifier.LooksLikeSensitiveValue(value).ShouldBe(expected);
    }

    /// <summary>Only Safe, Money, Code, State, Country, Year and NonPersonalDate are not sensitive.</summary>
    [Fact]
    public void IsSensitive_OnlyPassThroughTypesAreNot()
    {
        Enum.GetValues<SensitiveDataType>().Where(t => !t.IsSensitive()).ShouldBe(
            [SensitiveDataType.Safe, SensitiveDataType.Money, SensitiveDataType.Code, SensitiveDataType.State,
                SensitiveDataType.Country, SensitiveDataType.Year, SensitiveDataType.NonPersonalDate],
            ignoreOrder: true);
    }

    [Fact]
    public void Classify_Plan_KeepsIndexHeaderAndReason()
    {
        var plan = _classifier.Classify(3, "SSN", ["123-45-6789"]);

        plan.Index.ShouldBe(3);
        plan.Header.ShouldBe("SSN");
        plan.Reason.ShouldNotBeNullOrWhiteSpace();
    }
}
