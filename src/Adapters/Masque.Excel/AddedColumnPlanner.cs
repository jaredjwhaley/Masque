using System.Globalization;
using ClosedXML.Excel;
using Masque.Core.Tables;

namespace Masque.Excel;

/// <summary>
/// Works out how a new column is written beside a sheet's table, and refuses sheets where it could cover, join or
/// misread something already there.
/// </summary>
internal static class AddedColumnPlanner
{
    /// <summary>Excel's built-in formats: General, the short date, and the short date with a time.</summary>
    private const uint GeneralFormat = 0;
    private const uint DateFormat = 14;
    private const uint DateTimeFormat = 22;

    /// <summary>The last column a sheet can have (XFD).</summary>
    private const int LastSheetColumn = 16_384;

    /// <summary>Wide enough for a date with a time; a date in a narrower column shows as ####.</summary>
    private const double MinimumWidth = 17;

    /// <summary>Excel counts 1900 as a leap year, so its day numbers match real dates only from March 1900.</summary>
    private static readonly DateTime FirstReliableDate = new(1900, 3, 1);

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss"];

    /// <summary>Plans the header and one cell per data row; blank formatted rows below or between them are left alone.</summary>
    /// <param name="name">The file's name, for messages.</param>
    /// <param name="workbook">The workbook, open for reading.</param>
    /// <param name="sheet">The table's sheet.</param>
    /// <param name="table">The table and where it sits.</param>
    /// <param name="addedColumn">The new column.</param>
    /// <returns>The cells to write.</returns>
    /// <exception cref="TableFileException">The sheet can't take the column safely; the message holds no cell value.</exception>
    public static TablePlan Plan(string name, IXLWorkbook workbook, IXLWorksheet sheet, SheetTable table, AddedColumn addedColumn)
    {
        var layout = table.Layout;
        var column = layout.FirstColumn + table.Table.Headers.Count;
        RefuseUnsafeSheet(name, workbook, sheet, column);

        var (value, format) = Resolve(addedColumn.Value);
        var writes = new List<CellWrite>
        {
            new(layout.SheetName, layout.HeaderRow, column, addedColumn.Header, StyleFrom: (layout.HeaderRow, column - 1)),
        };
        if (value is not null)
        {
            writes.AddRange(layout.DataRows.Select(row =>
                new CellWrite(layout.SheetName, row, column, value, StyleFrom: (row, column - 1), NumberFormatId: format)));
        }

        var width = Math.Max(MinimumWidth, addedColumn.Header.Length + 2);
        return new TablePlan(writes, [], value, new ColumnWidth(layout.SheetName, column, width));
    }

    /// <summary>The value as stored, with the format that shows it: ISO text that is a date becomes a true date.</summary>
    private static (object? Value, uint Format) Resolve(object? value) =>
        value is string text
            && DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date >= FirstReliableDate
                ? (date, date.TimeOfDay == TimeSpan.Zero ? DateFormat : DateTimeFormat)
                : (value, GeneralFormat);

    private static void RefuseUnsafeSheet(string name, IXLWorkbook workbook, IXLWorksheet sheet, int column)
    {
        if (FindProblem(workbook, sheet, column) is { } problem)
        {
            throw new TableFileException($"Sheet {sheet.Name} in {name} {problem}. Nothing was saved; add this column in Excel.");
        }
    }

    /// <summary>What makes a column unsafe to add, worded to follow the sheet's name, or null when it is safe.</summary>
    private static string? FindProblem(IXLWorkbook workbook, IXLWorksheet sheet, int column)
    {
        if (column > LastSheetColumn)
        {
            return "has no room for another column";
        }

        if (workbook.Worksheets.Any(other => other.CellsUsed(cell => cell.HasFormula).Any()))
        {
            return "is in a workbook with formulas, which might need to cover the new column";
        }

        if (sheet.Tables.Any())
        {
            return "uses an Excel table (Format as Table), which the new column would fall outside";
        }

        if (sheet.MergedRanges.Any(range =>
            range.RangeAddress.FirstAddress.ColumnNumber <= column && range.RangeAddress.LastAddress.ColumnNumber >= column))
        {
            return "has merged cells where the new column goes";
        }

        // The next column is checked too: content there would join the table once the gap is filled.
        return new[] { column, Math.Min(column + 1, LastSheetColumn) }.Any(number => sheet.Column(number).CellsUsed(XLCellsUsedOptions.Contents).Any())
            ? "has other content where the new column goes, or right beside it"
            : null;
    }
}
