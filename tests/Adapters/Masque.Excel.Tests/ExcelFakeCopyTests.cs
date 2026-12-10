using ClosedXML.Excel;
using Masque.Core;
using Masque.Core.Detection;
using Masque.Core.Fakes;
using Masque.Core.Policy;
using Masque.Core.Tables;
using Masque.Core.Vault;

namespace Masque.Excel.Tests;

/// <summary>
/// End to end on a real workbook (synthetic values): a fake copy keeps each cell's type, so a number stays a number
/// and a date stays a date with its display format, while kept columns and the source file are untouched.
/// </summary>
public sealed class ExcelFakeCopyTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "masque-tests", $"{Guid.NewGuid():N}");

    public ExcelFakeCopyTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Name, SSN stored as a number, birth date, pay and a pay date, one row.</summary>
    private string BuildWorkbook()
    {
        var path = Path.Combine(_folder, "payroll.xlsx");
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Export");
        string[] headers = ["Name", "SSN", "BirthDate", "GrossPay", "PayDate"];
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headers[column];
        }

        sheet.Cell(2, 1).Value = "Pat Smith";
        sheet.Cell(2, 2).Value = 123456789;
        sheet.Cell(2, 3).Value = new DateTime(1980, 2, 4);
        sheet.Cell(2, 3).Style.DateFormat.Format = "mm/dd/yyyy";
        sheet.Cell(2, 4).Value = 1250.5;
        sheet.Cell(2, 5).Value = new DateTime(2026, 12, 4);
        workbook.SaveAs(path);
        return path;
    }

    /// <summary>Faked cells keep their cell type and format; kept cells keep their values; the source is unchanged.</summary>
    [Fact]
    public void FakeCopy_KeepsCellTypesAndKeptValues()
    {
        var path = BuildWorkbook();
        var sourceBytes = File.ReadAllBytes(path);
        var maker = FakeMaker.CreateDefault(new InMemoryTokenVault(), new InMemoryTokenVault(), new CryptoRandomSource(), TimeProvider.System);
        var writer = new FakeCopyWriter(maker, ColumnClassifier.Default);
        SensitiveDataType[] types =
        [
            SensitiveDataType.Name, SensitiveDataType.Ssn, SensitiveDataType.DateOfBirth, SensitiveDataType.Money,
            SensitiveDataType.NonPersonalDate,
        ];

        var result = writer.Write(ExcelFile.Open(path), [types], MaskingRequirements.Strictest, FakeCopyWriter.DefaultCopyPath(path));

        result.CopyPath.ShouldBe(Path.Combine(_folder, "payroll.fake.xlsx"));
        File.ReadAllBytes(path).ShouldBe(sourceBytes);
        using var copy = new XLWorkbook(result.CopyPath);
        var row = copy.Worksheet("Export").Row(2);
        row.Cell(1).GetString().ShouldNotBe("Pat Smith");
        row.Cell(2).DataType.ShouldBe(XLDataType.Number);
        row.Cell(2).GetDouble().ToString("0").ShouldStartWith("9");
        row.Cell(3).DataType.ShouldBe(XLDataType.DateTime);
        row.Cell(3).GetDateTime().Year.ShouldBe(1980);
        row.Cell(3).Style.DateFormat.Format.ShouldBe("mm/dd/yyyy");
        row.Cell(4).GetDouble().ShouldBe(1250.5);
        row.Cell(5).GetDateTime().ShouldBe(new DateTime(2026, 12, 4));
    }
}
