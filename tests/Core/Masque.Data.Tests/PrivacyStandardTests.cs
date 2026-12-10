using System.Data.Common;
using Masque.Core;
using Masque.Core.Config;
using Masque.Core.Policy;
using Masque.Data.Tests.TestSupport;
using static Masque.Data.Tests.TestSupport.MasqueHarness;

namespace Masque.Data.Tests;

/// <summary>
/// Pins down how a policy's privacy standards reach query results: a type the standards let stay comes back raw
/// (its values still checked one by one), and a session or a single command may add standards to mask more, never fewer.
/// </summary>
public sealed class PrivacyStandardTests
{
    private const string DiabetesCode = "E11.9";
    private static readonly string[] DiagnosisHeaders = ["Id", "Dx"];

    /// <summary>Under HIPAA alone a diagnosis code isn't an identifier, so it comes back as it is.</summary>
    [Fact]
    public void HipaaOnly_diagnosis_codes_pass_through()
    {
        using var harness = CreateWithDiagnoses();
        using var connection = harness.Gate(standards: [PrivacyStandard.HipaaSafeHarbor]).Wrap(harness.Inner);

        Scalar(connection, "SELECT Dx FROM Diagnoses WHERE Id = 1").ShouldBe(DiabetesCode);
    }

    /// <summary>A policy naming no standards applies them all, and GDPR masks health data.</summary>
    [Fact]
    public void No_standards_named_masks_diagnosis_codes()
    {
        using var harness = CreateWithDiagnoses();
        using var connection = harness.Gate().Wrap(harness.Inner);

        Scalar(connection, "SELECT Dx FROM Diagnoses WHERE Id = 1").ShouldNotBe(DiabetesCode);
    }

    /// <summary>A connection may add GDPR to a HIPAA policy, which masks diagnosis codes for that connection.</summary>
    [Fact]
    public void Connection_can_add_a_standard()
    {
        using var harness = CreateWithDiagnoses();
        using var connection = harness.Gate(standards: [PrivacyStandard.HipaaSafeHarbor])
            .Wrap(harness.Inner, additionalStandards: [PrivacyStandard.Gdpr]);

        Scalar(connection, "SELECT Dx FROM Diagnoses WHERE Id = 1").ShouldNotBe(DiabetesCode);
    }

    /// <summary>One command may add GDPR; the next command on the same connection is back to the policy's standards.</summary>
    [Fact]
    public void Command_can_add_a_standard()
    {
        using var harness = CreateWithDiagnoses();
        using var connection = harness.Gate(standards: [PrivacyStandard.HipaaSafeHarbor]).Wrap(harness.Inner);

        using var stricterCommand = (MaskingDbCommand)connection.CreateCommand();
        stricterCommand.CommandText = "SELECT Dx FROM Diagnoses WHERE Id = 1";
        stricterCommand.AdditionalStandards = [PrivacyStandard.Gdpr];

        stricterCommand.ExecuteScalar().ShouldNotBe(DiabetesCode);
        Scalar(connection, "SELECT Dx FROM Diagnoses WHERE Id = 1").ShouldBe(DiabetesCode);
    }

    /// <summary>A kept column still checks each value: a stray SSN in it is masked, the codes beside it are not.</summary>
    [Fact]
    public void Kept_column_masks_a_stray_sensitive_value()
    {
        using var harness = CreateWithDiagnoses();
        harness.Run("INSERT INTO Diagnoses VALUES (3, '900-33-3333')");
        using var connection = harness.Gate(standards: [PrivacyStandard.HipaaSafeHarbor]).Wrap(harness.Inner);

        Scalar(connection, "SELECT Dx FROM Diagnoses WHERE Id = 3").ShouldNotBe("900-33-3333");
        Scalar(connection, "SELECT Dx FROM Diagnoses WHERE Id = 1").ShouldBe(DiabetesCode);
    }

    /// <summary>A reviewed pay-date column comes back raw: no standard masks a date that isn't about a person.</summary>
    [Fact]
    public void Non_personal_dates_pass_through()
    {
        using var harness = CreateWithPayDates();
        using var connection = harness.Gate().Wrap(harness.Inner);

        Scalar(connection, "SELECT PayDate FROM Payments WHERE Id = 1").ShouldBe("2026-12-04");
    }

    /// <summary>A value in a pay-date column that isn't a date is masked (fail closed), the dates beside it are not.</summary>
    [Fact]
    public void Non_personal_date_column_masks_a_stray_value()
    {
        using var harness = CreateWithPayDates();
        harness.Run("INSERT INTO Payments VALUES (2, 'Pat Smith')");
        using var connection = harness.Gate().Wrap(harness.Inner);

        Scalar(connection, "SELECT PayDate FROM Payments WHERE Id = 2").ShouldNotBe("Pat Smith");
        Scalar(connection, "SELECT PayDate FROM Payments WHERE Id = 1").ShouldBe("2026-12-04");
    }

    /// <summary>The standard harness plus a reviewed Payments table whose PayDate column is a non-personal date.</summary>
    private static MasqueHarness CreateWithPayDates()
    {
        var harness = Create();
        harness.Run("""
            CREATE TABLE Payments (Id INTEGER PRIMARY KEY, PayDate TEXT);
            INSERT INTO Payments VALUES (1, '2026-12-04');
            """);
        harness.Configs.Save(new MaskConfig(SchemaFingerprint.Compute(["Id", "PayDate"]), ReviewedByPerson: true,
        [
            new ColumnRule("Id", SensitiveDataType.Safe, "test"),
            new ColumnRule("PayDate", SensitiveDataType.NonPersonalDate, "test"),
        ]));
        return harness;
    }

    /// <summary>The standard harness plus a reviewed Diagnoses table whose Dx column holds ICD-10 codes.</summary>
    private static MasqueHarness CreateWithDiagnoses()
    {
        var harness = Create();
        harness.Run($"""
            CREATE TABLE Diagnoses (Id INTEGER PRIMARY KEY, Dx TEXT);
            INSERT INTO Diagnoses VALUES (1, '{DiabetesCode}');
            INSERT INTO Diagnoses VALUES (2, 'I10');
            """);
        harness.Configs.Save(new MaskConfig(SchemaFingerprint.Compute(DiagnosisHeaders), ReviewedByPerson: true,
        [
            new ColumnRule("Id", SensitiveDataType.Safe, "test"),
            new ColumnRule("Dx", SensitiveDataType.DiagnosisCode, "test"),
        ]));
        return harness;
    }

    private static object? Scalar(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
