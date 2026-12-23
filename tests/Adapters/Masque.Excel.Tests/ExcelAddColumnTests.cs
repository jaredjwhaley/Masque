using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Masque.Core.Tables;

namespace Masque.Excel.Tests;

/// <summary>Pins down adding a column with one value to an Excel sheet (made-up values).</summary>
public sealed class ExcelAddColumnTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "masque-tests", $"{Guid.NewGuid():N}")).FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>
    /// Headers in row 2 from column B, three data rows with a gap, bordered blank rows below, and a second sheet.
    /// </summary>
    private string Build(Action<IXLWorksheet>? change = null)
    {
        var path = Path.Combine(_folder, "export.xlsx");
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Export");
        sheet.Cell("B2").Value = "Name";
        sheet.Cell("C2").Value = "Hired";
        sheet.Cell("D2").Value = "Hours";
        sheet.Range("B2:D2").Style.Font.Bold = true;
        foreach (var row in new[] { 3, 4, 6 })
        {
            sheet.Cell(row, 2).Value = $"Person {row}";
            sheet.Cell(row, 3).Value = new DateTime(2020, 1, row);
            sheet.Cell(row, 4).Value = row + 0.25;
        }

        sheet.Range("B3:E12").Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        workbook.AddWorksheet("Other").Cell("A1").Value = "Note";
        change?.Invoke(sheet);
        workbook.SaveAs(path);
        return path;
    }

    private static TableChanges[] Add(object? value, string header = "PayDate") =>
        [TableChanges.None with { AddedColumn = new AddedColumn(header, value) }, TableChanges.None];

    /// <summary>Every cell's XML by sheet and address, to compare what a save changed.</summary>
    private static Dictionary<string, string> RawCells(string path)
    {
        using var document = SpreadsheetDocument.Open(path, isEditable: false);
        return document.WorkbookPart!.WorksheetParts
            .SelectMany(part => part.Worksheet.Descendants<Cell>().Select(cell => ($"{part.Uri}!{cell.CellReference}", cell.OuterXml)))
            .ToDictionary(pair => pair.Item1, pair => pair.OuterXml);
    }

    /// <summary>
    /// An ISO date becomes a true date shown as one, in data rows only (not the gap or the bordered blank rows); the
    /// header takes its neighbor's look and every existing cell keeps its exact XML.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddColumn_IsoDate_FillsDataRowsWithTrueDates(bool asCopy)
    {
        var path = Build();
        var before = RawCells(path);
        var file = ExcelFile.Open(path);

        var written = asCopy ? file.SaveCopy(Add("2026-12-25"), "copy.xlsx") : path;
        var backup = asCopy ? path : file.Save(Add("2026-12-25"));

        RawCells(backup).ShouldBe(before);
        var after = RawCells(written);
        string[] added = ["E2", "E3", "E4", "E6"];
        foreach (var (address, xml) in before.Where(cell => !added.Any(name => cell.Key.EndsWith($"sheet1.xml!{name}", StringComparison.Ordinal))))
        {
            after[address].ShouldBe(xml);
        }

        using var workbook = new XLWorkbook(written);
        var sheet = workbook.Worksheet("Export");
        sheet.Cell("E2").GetString().ShouldBe("PayDate");
        sheet.Cell("E2").Style.Font.Bold.ShouldBeTrue();
        foreach (var row in new[] { 3, 4, 6 })
        {
            sheet.Cell(row, 5).DataType.ShouldBe(XLDataType.DateTime);
            sheet.Cell(row, 5).GetDateTime().ShouldBe(new DateTime(2026, 12, 25));
            sheet.Cell(row, 5).Style.NumberFormat.NumberFormatId.ShouldBe(14);
        }

        new[] { 5, 7, 12 }.ShouldAllBe(row => sheet.Cell(row, 5).IsEmpty());
        sheet.Column(5).Width.ShouldBeGreaterThan(10, "a narrow column shows a date as ####");
        ExcelFile.Open(written).Tables[0].Rows.Count.ShouldBe(3);
    }

    /// <summary>Text stays text (digits and formula-like text too), numbers are numbers, and NULL adds only the header.</summary>
    [Theory]
    [InlineData("Weekly", XLDataType.Text)]
    [InlineData("007", XLDataType.Text)]
    [InlineData("=1+1", XLDataType.Text)]
    [InlineData(40L, XLDataType.Number)]
    [InlineData(-1.5, XLDataType.Number)]
    [InlineData(null, XLDataType.Blank)]
    public void AddColumn_OtherValues_KeepTheirKind(object? value, XLDataType expected)
    {
        var path = Build();

        ExcelFile.Open(path).Save(Add(value, "Extra"));

        using var workbook = new XLWorkbook(path);
        var cell = workbook.Worksheet("Export").Cell("E3");
        cell.DataType.ShouldBe(expected);
        cell.HasFormula.ShouldBeFalse();
        workbook.Worksheet("Export").Cell("E2").GetString().ShouldBe("Extra");
        ExcelFile.Open(path).Tables[0].Rows[0][3].ShouldBe(CellText.From(value));
    }

    /// <summary>A plain workbook with no blank formatted rows and no column widths works too.</summary>
    [Fact]
    public void AddColumn_PlainSheet_Works()
    {
        var path = Path.Combine(_folder, "plain.xlsx");
        using (var workbook = new XLWorkbook())
        {
            var sheet = workbook.AddWorksheet("Plain");
            sheet.Cell("A1").Value = "Id";
            sheet.Cell("A2").Value = 1;
            workbook.SaveAs(path);
        }

        ExcelFile.Open(path).Save([TableChanges.None with { AddedColumn = new AddedColumn("PayDate", "2026-12-25") }]);

        ExcelFile.Open(path).Tables[0].Rows.ShouldHaveSingleItem().ShouldBe(["1", "2026-12-25"]);
    }

    /// <summary>
    /// Sheets where a new column could cover, join or misread something are refused before anything is written, naming
    /// no value: content in or right beside the new column, merged cells across it, an Excel table, or any formula.
    /// </summary>
    [Theory]
    [InlineData("content in the column")]
    [InlineData("content beside the column")]
    [InlineData("merged cells")]
    [InlineData("Excel table")]
    [InlineData("formula")]
    public void AddColumn_UnsafeSheet_IsRefusedAndWritesNothing(string problem)
    {
        var path = Build(sheet =>
        {
            switch (problem)
            {
                case "content in the column": sheet.Cell("E20").Value = "stray"; break;
                case "content beside the column": sheet.Cell("F4").Value = "stray"; break;
                case "merged cells": sheet.Range("D8:F8").Merge(); break;
                case "Excel table": sheet.Range("B2:D6").CreateTable(); break;
                default: sheet.Cell("D6").FormulaA1 = "D3+D4"; break;
            }
        });
        var before = File.ReadAllBytes(path);

        Should.Throw<TableFileException>(() => ExcelFile.Open(path).Save(Add("2026-12-25"))).Message.ShouldNotContain("stray");

        File.ReadAllBytes(path).ShouldBe(before);
        Directory.GetFiles(_folder).ShouldHaveSingleItem();
    }
}
