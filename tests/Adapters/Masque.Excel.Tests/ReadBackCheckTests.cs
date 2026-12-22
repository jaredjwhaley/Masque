using ClosedXML.Excel;
using Masque.Core.Tables;

namespace Masque.Excel.Tests;

/// <summary>
/// Pins down the last check before an Excel save: the new workbook is read back the way Masque reads any workbook, and
/// unless every table reads exactly as intended, the save is refused with a message that names where, never what.
/// </summary>
public sealed class ReadBackCheckTests
{
    /// <summary>A small synthetic workbook, as bytes: one "Export" sheet with a header and two rows.</summary>
    private static byte[] Workbook()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Export");
        sheet.Cell("A1").Value = "Name";
        sheet.Cell("B1").Value = "Pay";
        sheet.Cell("A2").Value = "Ana";
        sheet.Cell("B2").Value = 10.5;
        sheet.Cell("A3").Value = "Lee";
        sheet.Cell("B3").Value = 20;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static TableData Table(params IReadOnlyList<string?>[] rows) => new("Export", ["Name", "Pay"], rows);

    /// <summary>A workbook that reads back as the expected tables passes.</summary>
    [Fact]
    public void Verify_WorkbookReadsAsExpected_Passes()
    {
        Should.NotThrow(() => ReadBackCheck.Verify("book.xlsx", Workbook(), [Table(["Ana", "10.5"], ["Lee", "20"])]));
    }

    /// <summary>An empty text cell and a missing one mean the same thing (no value), as they do when Masque loads a table.</summary>
    [Fact]
    public void Verify_EmptyTextAndNoValue_AreTheSame()
    {
        Should.NotThrow(() => ReadBackCheck.Verify("book.xlsx", Workbook(), [Table(["Ana", "10.5"], ["Lee", "20", ""])]));
    }

    /// <summary>A cell that reads back differently is refused, naming the sheet, row and column but not either value.</summary>
    [Fact]
    public void Verify_CellDiffers_IsRefusedWithoutValues()
    {
        var error = Should.Throw<TableFileException>(
            () => ReadBackCheck.Verify("book.xlsx", Workbook(), [Table(["Ana", "10.49"], ["Lee", "20"])]));

        error.Message.ShouldContain("Export");
        error.Message.ShouldContain("Pay");
        error.Message.ShouldNotContain("10.5");
        error.Message.ShouldNotContain("10.49");
        error.Message.ShouldNotContain("Ana");
    }

    /// <summary>A missing or extra row is refused.</summary>
    [Fact]
    public void Verify_RowCountDiffers_IsRefused()
    {
        Should.Throw<TableFileException>(() => ReadBackCheck.Verify("book.xlsx", Workbook(), [Table(["Ana", "10.5"])]));
    }

    /// <summary>A missing table (sheet) is refused.</summary>
    [Fact]
    public void Verify_TableCountDiffers_IsRefused()
    {
        Should.Throw<TableFileException>(
            () => ReadBackCheck.Verify("book.xlsx", Workbook(), [Table(["Ana", "10.5"], ["Lee", "20"]), Table()]));
    }
}
