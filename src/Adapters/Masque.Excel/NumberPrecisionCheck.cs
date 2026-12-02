using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Masque.Core.Tables;

namespace Masque.Excel;

/// <summary>
/// Refuses, before anything is written, to save a workbook through ClosedXML when it holds a number ClosedXML would
/// change. ClosedXML writes every number with 15 significant digits (what Excel shows), so a stored value with float
/// noise, such as 55.379999999999995, would come back as a different number (55.38).
/// </summary>
internal static class NumberPrecisionCheck
{
    /// <summary>The significant digits ClosedXML keeps when it writes a number.</summary>
    private const string LibraryPrecision = "G15";

    /// <summary>Refuses the workbook when any stored number has more digits than the library keeps.</summary>
    /// <param name="name">The workbook's file name, for messages.</param>
    /// <param name="content">The workbook as it is on disk.</param>
    /// <exception cref="TableFileException">A number would change. The message names its cell and sheet, never its value.</exception>
    public static void RefuseNumbersTheLibraryWouldRound(string name, byte[] content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(content);

        using var stream = new MemoryStream(content, writable: false);
        using var document = SpreadsheetDocument.Open(stream, isEditable: false);
        var workbook = document.WorkbookPart;
        foreach (var sheet in workbook?.Workbook.Sheets?.Elements<Sheet>() ?? [])
        {
            if (sheet.Id?.Value is not { } id || workbook!.GetPartById(id) is not WorksheetPart worksheetPart)
            {
                continue;
            }

            var rounded = worksheetPart.Worksheet.Descendants<Cell>().FirstOrDefault(WouldRound);
            if (rounded is not null)
            {
                throw new TableFileException(
                    $"{name} holds numbers with more digits than Masque's Excel library keeps when it adds or deletes rows (the first is cell {rounded.CellReference?.Value} on sheet {sheet.Name?.Value}). Nothing was saved; make this change in Excel. Updates without added or deleted rows keep every number exactly.");
            }
        }
    }

    /// <summary>Whether a cell stores a number (its own value or a formula's result) that 15 significant digits can't hold.</summary>
    private static bool WouldRound(Cell cell)
    {
        if (cell.DataType is not null && cell.DataType.Value != CellValues.Number)
        {
            return false;
        }

        var text = cell.CellValue?.Text;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
        {
            return false;
        }

        return double.Parse(value.ToString(LibraryPrecision, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) != value;
    }
}
