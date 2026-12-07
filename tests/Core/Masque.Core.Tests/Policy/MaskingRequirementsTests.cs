using Masque.Core.Policy;

namespace Masque.Core.Tests.Policy;

/// <summary>
/// Pins down how the privacy standards a policy names decide what is masked: each standard requires its own types,
/// several standards combine to the strictest treatment, and naming none applies every standard (fail closed).
/// </summary>
public class MaskingRequirementsTests
{
    private static readonly PrivacyStandard[] EveryStandard = Enum.GetValues<PrivacyStandard>();

    /// <summary>No standards named, null or empty, means every standard applies: the strictest default.</summary>
    [Fact]
    public void For_NoStandards_AppliesEveryStandard()
    {
        MaskingRequirements.For(null).Standards.ShouldBe(EveryStandard, ignoreOrder: true);
        MaskingRequirements.For([]).Standards.ShouldBe(EveryStandard, ignoreOrder: true);
    }

    /// <summary>
    /// HIPAA Safe Harbor (45 CFR 164.514(b)(2)) removes its 18 identifiers; years, states, diagnoses and race may stay;
    /// ages over 89 and birth years pointing to them are grouped rather than removed.
    /// </summary>
    [Theory]
    [InlineData(SensitiveDataType.Name, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.Ssn, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.Date, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.Zip, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.CreditCard, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.FreeText, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.Age, MaskingTreatment.Generalize)]
    [InlineData(SensitiveDataType.BirthYear, MaskingTreatment.Generalize)]
    [InlineData(SensitiveDataType.Year, MaskingTreatment.Keep)]
    [InlineData(SensitiveDataType.State, MaskingTreatment.Keep)]
    [InlineData(SensitiveDataType.DiagnosisCode, MaskingTreatment.Keep)]
    [InlineData(SensitiveDataType.SpecialCategory, MaskingTreatment.Keep)]
    [InlineData(SensitiveDataType.Money, MaskingTreatment.Keep)]
    public void TreatmentOf_HipaaSafeHarbor(SensitiveDataType type, MaskingTreatment expected)
    {
        MaskingRequirements.For([PrivacyStandard.HipaaSafeHarbor]).TreatmentOf(type).ShouldBe(expected);
    }

    /// <summary>PCI DSS protects card numbers (and free text, which could hold one); it says nothing about names.</summary>
    [Theory]
    [InlineData(SensitiveDataType.CreditCard, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.FreeText, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.Name, MaskingTreatment.Keep)]
    [InlineData(SensitiveDataType.DiagnosisCode, MaskingTreatment.Keep)]
    public void TreatmentOf_PciDss(SensitiveDataType type, MaskingTreatment expected)
    {
        MaskingRequirements.For([PrivacyStandard.PciDss]).TreatmentOf(type).ShouldBe(expected);
    }

    /// <summary>GDPR masks identifiers plus Art. 9 special categories, health data (diagnoses) included.</summary>
    [Theory]
    [InlineData(SensitiveDataType.Name, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.DiagnosisCode, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.SpecialCategory, MaskingTreatment.Mask)]
    [InlineData(SensitiveDataType.Age, MaskingTreatment.Keep)]
    [InlineData(SensitiveDataType.State, MaskingTreatment.Keep)]
    public void TreatmentOf_Gdpr(SensitiveDataType type, MaskingTreatment expected)
    {
        MaskingRequirements.For([PrivacyStandard.Gdpr]).TreatmentOf(type).ShouldBe(expected);
    }

    /// <summary>Several standards combine to the strictest treatment any of them asks for.</summary>
    [Fact]
    public void TreatmentOf_SeveralStandards_StrictestWins()
    {
        var requirements = MaskingRequirements.For([PrivacyStandard.HipaaSafeHarbor, PrivacyStandard.Gdpr]);

        requirements.TreatmentOf(SensitiveDataType.Age).ShouldBe(MaskingTreatment.Generalize);
        requirements.TreatmentOf(SensitiveDataType.DiagnosisCode).ShouldBe(MaskingTreatment.Mask);
        requirements.TreatmentOf(SensitiveDataType.Year).ShouldBe(MaskingTreatment.Keep);
    }

    /// <summary>Unknown content is masked under every standard, so a column nothing recognized never leaks.</summary>
    [Fact]
    public void Masks_FreeText_UnderEveryStandard()
    {
        EveryStandard.ShouldAllBe(standard => MaskingRequirements.For(new[] { standard }).Masks(SensitiveDataType.FreeText));
    }

    /// <summary><c>IsSensitive</c> means "masked under the strictest requirements", so the two never disagree.</summary>
    [Fact]
    public void IsSensitive_MatchesTheStrictestRequirements()
    {
        Enum.GetValues<SensitiveDataType>().ShouldAllBe(type => type.IsSensitive() == MaskingRequirements.Strictest.Masks(type));
    }
}
