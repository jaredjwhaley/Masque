using Masque.Core.Detection;
using Masque.Core.Fakes;
using Masque.Core.Policy;
using Masque.Core.Tables;
using Masque.Core.Tests.TestSupport;
using Masque.Core.Vault;

namespace Masque.Core.Tests.Tables;

/// <summary>
/// Pins down <see cref="FakeCopyWriter"/>: a fake copy replaces every value the privacy standards require masked with
/// a realistic fake, copies kept values (amounts, codes, pay dates) as they are, and still fakes a stray sensitive
/// value in a kept column. It writes through the file's own save-as, so the source is never touched, and reports only
/// counts, never values.
/// </summary>
public class FakeCopyWriterTests
{
    private static readonly string[] Headers = ["Name", "SSN", "GrossPay", "DeptCode", "PayDate"];

    private static readonly SensitiveDataType[] ColumnTypes =
    [
        SensitiveDataType.Name, SensitiveDataType.Ssn, SensitiveDataType.Money, SensitiveDataType.Code,
        SensitiveDataType.NonPersonalDate,
    ];

    private readonly FakeMaker _maker = FakeMaker.CreateDefault(
        new InMemoryTokenVault(), new InMemoryTokenVault(), new SeededRandomSource(), TimeProvider.System);

    private FakeCopyWriter CreateWriter() => new(_maker, ColumnClassifier.Default);

    /// <summary>Masked columns get fakes; kept columns are not in the change list, so the file keeps them exactly.</summary>
    [Fact]
    public void Write_FakesMaskedColumnsKeepsTheRest()
    {
        var file = new RecordingTableFile(Headers, [["Pat Smith", "123-45-6789", "1250.00", "HR", "2026-12-04"]]);

        CreateWriter().Write(file, [ColumnTypes], MaskingRequirements.Strictest, "people.fake.csv");

        var changedColumns = file.SavedChanges![0].Updates.Select(update => update.Column);
        changedColumns.ShouldBe([0, 1]);
        file.SavedChanges[0].Updates.ShouldAllBe(update => update.Value is string);
        file.SavedChanges[0].Updates.Select(update => (string)update.Value!).ShouldNotContain("Pat Smith");
    }

    /// <summary>A value that looks sensitive in a kept column (an SSN in a code column) is faked anyway.</summary>
    [Fact]
    public void Write_StraySensitiveValueInKeptColumn_IsFaked()
    {
        var file = new RecordingTableFile(Headers, [["Pat Smith", "123-45-6789", "1250.00", "900-33-3333", "2026-12-04"]]);

        var result = CreateWriter().Write(file, [ColumnTypes], MaskingRequirements.Strictest, "people.fake.csv");

        var codeChange = file.SavedChanges![0].Updates.Single(update => update.Column == 3);
        codeChange.Value.ShouldNotBe("900-33-3333");
        result.StrayValuesFaked.ShouldBe(1);
    }

    /// <summary>What is masked follows the standards passed in: HIPAA alone keeps diagnosis codes, GDPR fakes them.</summary>
    [Fact]
    public void Write_FollowsTheStandards()
    {
        var hipaaFile = new RecordingTableFile(["Dx"], [["E11.9"]]);
        var allFile = new RecordingTableFile(["Dx"], [["E11.9"]]);
        SensitiveDataType[] types = [SensitiveDataType.DiagnosisCode];

        CreateWriter().Write(hipaaFile, [types], MaskingRequirements.For([PrivacyStandard.HipaaSafeHarbor]), "a.fake.csv");
        CreateWriter().Write(allFile, [types], MaskingRequirements.Strictest, "b.fake.csv");

        hipaaFile.SavedChanges![0].Updates.ShouldBeEmpty();
        allFile.SavedChanges![0].Updates.ShouldHaveSingleItem();
    }

    /// <summary>The result holds the copy's path and counts per type, which is all a caller may show.</summary>
    [Fact]
    public void Write_ReturnsCountsOnly()
    {
        var file = new RecordingTableFile(Headers,
        [
            ["Pat Smith", "123-45-6789", "1250.00", "HR", "2026-12-04"],
            ["Lee Jones", "987-65-4321", "980.00", "IT", "2026-12-04"],
            ["Pat Smith", "", "75.00", "HR", "2026-12-04"],
        ]);

        var result = CreateWriter().Write(file, [ColumnTypes], MaskingRequirements.Strictest, "people.fake.csv");

        result.CopyPath.ShouldBe("people.fake.csv");
        result.RowCount.ShouldBe(3);
        result.FakedCellCounts[SensitiveDataType.Name].ShouldBe(3);
        result.FakedCellCounts[SensitiveDataType.Ssn].ShouldBe(2);
        result.FakedCellCounts.ShouldNotContainKey(SensitiveDataType.Money);
    }

    /// <summary>The same person in two files gets the same fakes, so joins between fake copies still work.</summary>
    [Fact]
    public void Write_SameValueInTwoFiles_SameFake()
    {
        var payroll = new RecordingTableFile(["SSN"], [["123-45-6789"]]);
        var benefits = new RecordingTableFile(["MemberSSN"], [["123-45-6789"]]);
        SensitiveDataType[] types = [SensitiveDataType.Ssn];
        var writer = CreateWriter();

        writer.Write(payroll, [types], MaskingRequirements.Strictest, "payroll.fake.csv");
        writer.Write(benefits, [types], MaskingRequirements.Strictest, "benefits.fake.csv");

        benefits.SavedChanges![0].Updates[0].Value.ShouldBe(payroll.SavedChanges![0].Updates[0].Value);
    }

    /// <summary>A column with no reviewed type (more columns than the config lists) is faked as free text.</summary>
    [Fact]
    public void Write_ColumnWithoutType_IsFakedAsFreeText()
    {
        var file = new RecordingTableFile(["Name", "Extra"], [["Pat Smith", "anything at all"]]);

        var result = CreateWriter().Write(file, [[SensitiveDataType.Name]], MaskingRequirements.Strictest, "people.fake.csv");

        result.FakedCellCounts[SensitiveDataType.FreeText].ShouldBe(1);
    }

    /// <summary>Blank cells stay blank and aren't counted.</summary>
    [Fact]
    public void Write_BlankCells_AreNotChanged()
    {
        var file = new RecordingTableFile(["SSN"], [[null], ["  "]]);

        var result = CreateWriter().Write(file, [[SensitiveDataType.Ssn]], MaskingRequirements.Strictest, "people.fake.csv");

        file.SavedChanges![0].Updates.ShouldBeEmpty();
        result.FakedCellCounts.ShouldBeEmpty();
    }

    /// <summary>A whole number stays a number (an SSN stored as a number in a spreadsheet), so cell types don't change.</summary>
    [Fact]
    public void Write_WholeNumberValue_WrittenAsNumber()
    {
        var file = new RecordingTableFile(["SSN"], [["123456789"]]);

        CreateWriter().Write(file, [[SensitiveDataType.Ssn]], MaskingRequirements.Strictest, "people.fake.xlsx");

        file.SavedChanges![0].Updates[0].Value.ShouldBeOfType<long>();
    }

    /// <summary>The copy is written with the file's save-as; the source itself is never saved.</summary>
    [Fact]
    public void Write_UsesSaveCopyNeverSave()
    {
        var file = new RecordingTableFile(["SSN"], [["123-45-6789"]]);

        CreateWriter().Write(file, [[SensitiveDataType.Ssn]], MaskingRequirements.Strictest, "people.fake.csv");

        file.SavedCopyPath.ShouldBe("people.fake.csv");
        file.SaveCalled.ShouldBeFalse();
    }

    /// <summary>The default copy name sits beside the source and keeps its extension, so it stays as protected.</summary>
    [Theory]
    [InlineData(@"C:\data\payroll.csv", @"C:\data\payroll.fake.csv")]
    [InlineData(@"C:\data\book.xlsx", @"C:\data\book.fake.xlsx")]
    public void DefaultCopyPath_InsertsFakeMarker(string sourcePath, string expected)
    {
        FakeCopyWriter.DefaultCopyPath(sourcePath).ShouldBe(expected);
    }

    /// <summary>Fake copies are skipped by folder scans, like backups, so they never join the real tables.</summary>
    [Fact]
    public void IsWorkFile_FakeCopy_IsTrue()
    {
        MasqueFileNames.IsWorkFile(@"C:\data\payroll.fake.csv").ShouldBeTrue();
        MasqueFileNames.IsWorkFile(@"C:\data\payroll.csv").ShouldBeFalse();
    }

    /// <summary>A table file that records what it was asked to save instead of writing anything.</summary>
    private sealed class RecordingTableFile(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string?>> rows) : ITableFile
    {
        public string Path => @"C:\data\people.csv";

        public IReadOnlyList<TableData> Tables { get; } = [new TableData("people", headers, rows)];

        public FileStamp Stamp { get; } = new(0, DateTime.UnixEpoch);

        public ITableFile WithoutHeaderRow(IReadOnlySet<int> tableIndexes) => throw new NotSupportedException();

        public IReadOnlyList<TableChanges>? SavedChanges { get; private set; }

        public string? SavedCopyPath { get; private set; }

        public bool SaveCalled { get; private set; }

        public string Save(IReadOnlyList<TableChanges> changes)
        {
            SaveCalled = true;
            return "backup";
        }

        public string SaveCopy(IReadOnlyList<TableChanges> changes, string copyPath)
        {
            SavedChanges = changes;
            SavedCopyPath = copyPath;
            return copyPath;
        }
    }
}
