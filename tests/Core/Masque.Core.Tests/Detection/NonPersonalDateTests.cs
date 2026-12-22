using Masque.Core.Detection;

namespace Masque.Core.Tests.Detection;

/// <summary>
/// Pins down <see cref="SensitiveDataType.NonPersonalDate"/>: dates that describe a business event (a pay date, a
/// period end, a run date) rather than a person. HIPAA Safe Harbor removes only dates directly related to an
/// individual, so these pass through; everything about a person (hire, birth, service) stays masked.
/// </summary>
public class NonPersonalDateTests
{
    private readonly ColumnClassifier _classifier = ColumnClassifier.CreateDefault();

    private ColumnPlan Classify(string header, params string[] samples) => _classifier.Classify(0, header, samples);

    /// <summary>Payroll event headers with date values are proposed as non-personal dates.</summary>
    [Theory]
    [InlineData("Pay Date", new[] { "2026-12-04", "2026-12-11" })]
    [InlineData("CheckDate", new[] { "12/04/2026", "12/11/2026" })]
    [InlineData("Period End", new[] { "2026-12-05", "2026-12-12" })]
    [InlineData("PayPeriodStart", new[] { "11/22/2026", "11/29/2026" })]
    [InlineData("Run Date", new[] { "2026-12-04" })]
    [InlineData("Processing Date", new[] { "2026-12-04 08:15" })]
    [InlineData("Week Ending", new[] { "12/12/26" })]
    public void Classify_BusinessEventDate_IsNonPersonalDate(string header, string[] samples)
    {
        Classify(header, samples).Category.ShouldBe(SensitiveDataType.NonPersonalDate);
    }

    /// <summary>Dates about a person keep their masked type, even next to a payroll word.</summary>
    [Theory]
    [InlineData("Hire Date", new[] { "2019-03-04" }, SensitiveDataType.Date)]
    [InlineData("Termination Date", new[] { "2025-06-30" }, SensitiveDataType.Date)]
    [InlineData("Pay Period Hire Date", new[] { "2019-03-04" }, SensitiveDataType.Date)]
    [InlineData("Service Date", new[] { "2026-01-15" }, SensitiveDataType.Date)]
    [InlineData("Birth Date", new[] { "1980-02-29" }, SensitiveDataType.DateOfBirth)]
    public void Classify_PersonalDate_StaysMasked(string header, string[] samples, SensitiveDataType expected)
    {
        Classify(header, samples).Category.ShouldBe(expected);
    }

    /// <summary>A pay-date column with one value that isn't a date fails closed: one stray value could be anything.</summary>
    [Fact]
    public void Classify_PayDateWithStrayValue_IsMasked()
    {
        Classify("Pay Date", "2026-12-04", "Pat Smith").Category.IsSensitive().ShouldBeTrue();
    }

    /// <summary>A payroll word over non-date values (a pay rate) is not a date at all.</summary>
    [Fact]
    public void Classify_PayHeaderOverAmounts_IsNotADate()
    {
        Classify("Pay Rate", "25.50", "31.00").Category.ShouldNotBe(SensitiveDataType.NonPersonalDate);
    }

    /// <summary>No privacy standard masks a non-personal date.</summary>
    [Fact]
    public void IsSensitive_NonPersonalDate_IsFalse()
    {
        SensitiveDataType.NonPersonalDate.IsSensitive().ShouldBeFalse();
    }

    /// <summary>The tokenizer passes non-personal dates through unchanged.</summary>
    [Fact]
    public void Tokenize_NonPersonalDate_PassesThrough()
    {
        var tokenizer = Tokenizer.CreateDefault(new Masque.Core.Vault.InMemoryTokenVault(), CryptoRandomSource.Shared);

        tokenizer.Tokenize(SensitiveDataType.NonPersonalDate, "2026-12-04").ShouldBe("2026-12-04");
    }

    /// <summary>The date shape test the masker re-checks kept values with.</summary>
    [Theory]
    [InlineData("2026-12-04", true)]
    [InlineData("12/4/2026", true)]
    [InlineData("2026-12-04T08:15:00", true)]
    [InlineData("123-45-6789", false)]
    [InlineData("Pat Smith", false)]
    [InlineData("", false)]
    public void IsDate_ByShape(string value, bool expected)
    {
        DateDetector.IsDate(value).ShouldBe(expected);
    }
}
