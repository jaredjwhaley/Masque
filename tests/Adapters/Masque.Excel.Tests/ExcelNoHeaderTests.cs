using ClosedXML.Excel;
using Masque.Core.Tables;
using Masque.Excel;
using Shouldly;
using Xunit;

namespace Masque.Excel.Tests;

/// <summary>Worksheets read and saved without a header row (made-up values).</summary>
public sealed class ExcelNoHeaderTests : IDisposable
{
    private static readonly HashSet<int> FirstTable = [0];

    private readonly string _folder = Directory.CreateTempSubdirectory("masque-tests-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Three rows starting at B2; only the middle one reaches column D, and only the last starts at A.</summary>
    private ITableFile Open()
    {
        var path = Path.Combine(_folder, "roster.xlsx");
        using (var workbook = new XLWorkbook())
        {
            var sheet = workbook.AddWorksheet("Raw");
            sheet.Cell("B2").Value = "Maria";
            sheet.Cell("C2").Value = 38.5;
            sheet.Cell("B3").Value = "Bo";
            sheet.Cell("D3").Value = "late";
            sheet.Cell("A4").Value = "x";
            sheet.Cell("B4").Value = "Cy";
            workbook.SaveAs(path);
        }

        return ExcelFile.Open(path).WithoutHeaderRow(FirstTable);
    }

    /// <summary>The columns run from the leftmost cell of any row to the rightmost.</summary>
    [Fact]
    public void WithoutHeaderRow_CoversEveryRowsCells()
    {
        var table = Open().Tables[0];

        table.Headers.ShouldBe(["Column1", "Column2", "Column3", "Column4"]);
        table.Rows.Count.ShouldBe(3);
        table.Rows[0].ShouldBe([null, "Maria", "38.5", null]);
        table.Rows[1].ShouldBe([null, "Bo", null, "late"]);
    }

    /// <summary>Updating the first row changes that row on the sheet.</summary>
    [Fact]
    public void Save_FirstRow_IsUpdatedInPlace()
    {
        var file = Open();

        file.Save([new TableChanges([new CellChange(0, 2, 40L)], [], [])]);

        using var saved = new XLWorkbook(file.Path);
        saved.Worksheet("Raw").Cell("C2").GetDouble().ShouldBe(40);
        saved.Worksheet("Raw").Cell("B2").GetString().ShouldBe("Maria");
    }

    /// <summary>
    /// Deleting the only rows that reach the outer columns, and adding one, still saves: the table keeps its range though
    /// its edge cells are now blank.
    /// </summary>
    [Fact]
    public void Save_DeletingTheOuterCells_StillSaves()
    {
        var file = Open();

        file.Save([new TableChanges([], [1, 2], [[null, "Di", 8L, null]])]);

        using var saved = new XLWorkbook(file.Path);
        var sheet = saved.Worksheet("Raw");
        sheet.Cell("B2").GetString().ShouldBe("Maria");
        sheet.Cell("B3").GetString().ShouldBe("Di");
        sheet.Cell("D3").IsEmpty().ShouldBeTrue();
        sheet.Cell("B4").IsEmpty().ShouldBeTrue();
    }

    /// <summary>There is nowhere to write a new column's name, so the workbook is left alone.</summary>
    [Fact]
    public void Save_AddedColumn_IsRefused()
    {
        var file = Open();

        Should.Throw<TableFileException>(() => file.Save([TableChanges.None with { AddedColumn = new AddedColumn("PayDate", null) }]))
            .Message.ShouldContain("no header row");

        Directory.GetFiles(_folder).ShouldHaveSingleItem();
    }
}
