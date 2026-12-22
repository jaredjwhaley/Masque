namespace Masque.Core.Fakes.Rules;

/// <summary>
/// Diagnosis codes (masked when GDPR applies) become a common, harmless ICD-10 code such as a routine exam, so the
/// copy still holds valid codes without saying anything about anyone's health.
/// </summary>
public sealed class DiagnosisCodeFakeRule() : FakeRule(SensitiveDataType.DiagnosisCode, FakeRuleKind.Seeded)
{
    /// <inheritdoc />
    public override string Normalize(string rawValue) => base.Normalize(rawValue).ToUpperInvariant();

    /// <inheritdoc />
    public override string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        FakeLists.Pick(FakeLists.DiagnosisCodes, random);
}
