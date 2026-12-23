using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Masque.Core.Tables;

namespace Masque.Excel;

/// <summary>One cell to set, in sheet coordinates.</summary>
/// <param name="SheetName">The worksheet's name.</param>
/// <param name="Row">The sheet row number (1-based).</param>
/// <param name="Column">The sheet column number (1-based, A = 1).</param>
/// <param name="Value">The value: null (clear), <see cref="long"/>, finite <see cref="double"/>, <see cref="DateTime"/> or <see cref="string"/>.</param>
/// <param name="StyleFrom">
/// A cell (row, column) on the same sheet whose style the cell takes, or null to keep its own. Used when a date goes
/// into a blank cell, so it shows as the column's other dates do.
/// </param>
/// <param name="NumberFormatId">
/// A built-in number format to show the value in, or null to leave the format alone. The rest of the look (font,
/// border, fill) is then the cell's own if it has one, else that of <paramref name="StyleFrom"/>.
/// </param>
internal sealed record CellWrite(
    string SheetName, int Row, int Column, object? Value, (int Row, int Column)? StyleFrom = null, uint? NumberFormatId = null);

/// <summary>The width a new column needs.</summary>
/// <param name="SheetName">The worksheet's name.</param>
/// <param name="Column">The sheet column number (1-based).</param>
/// <param name="Width">The least width, in characters.</param>
internal sealed record ColumnWidth(string SheetName, int Column, double Width);

/// <summary>
/// Sets cell values straight in an .xlsx file's sheet XML, using the Open XML SDK. Only the given cells' elements
/// change; every other cell keeps its exact stored text, type and style, and parts of the file no write touches are
/// copied as they are. (Loading and saving the whole workbook through ClosedXML would rewrite every cell, and it rounds
/// numbers to 15 significant digits.)
/// </summary>
internal static class XlsxCellWriter
{
    /// <summary>Applies the writes to a copy of the workbook's content.</summary>
    /// <param name="name">The workbook's file name, for messages.</param>
    /// <param name="content">The workbook as it is on disk.</param>
    /// <param name="writes">The cells to set; the sheets must exist.</param>
    /// <param name="newColumns">Columns the writes add beside a table, or null.</param>
    /// <returns>The new content, or <paramref name="content"/> itself when there is nothing to write.</returns>
    /// <exception cref="TableFileException">The workbook can't be edited safely. The message holds no cell values.</exception>
    public static byte[] Write(string name, byte[] content, IReadOnlyList<CellWrite> writes, IReadOnlyList<ColumnWidth>? newColumns = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(writes);
        if (writes.Count == 0)
        {
            return content;
        }

        try
        {
            using var stream = new MemoryStream();
            stream.Write(content);
            stream.Position = 0;

            // Disposing the document saves the parts it changed back into the stream.
            using (var document = SpreadsheetDocument.Open(stream, isEditable: true))
            {
                var workbook = document.WorkbookPart
                    ?? throw new TableFileException($"{name} has no workbook part, so Masque can't save changes to it. Nothing was saved.");

                var formattedStyles = new FormattedStyles(workbook);
                foreach (var sheetWrites in writes.GroupBy(write => write.SheetName))
                {
                    var worksheet = Worksheet(name, workbook, sheetWrites.Key);
                    var sheetData = worksheet.GetFirstChild<SheetData>()
                        ?? throw new TableFileException($"Sheet {sheetWrites.Key} in {name} has no cell data to change. Nothing was saved.");

                    var rows = IndexRows(name, sheetData);
                    foreach (var write in sheetWrites)
                    {
                        Set(name, sheetData, rows, formattedStyles, write);
                    }

                    foreach (var newColumn in (newColumns ?? []).Where(column => column.SheetName == sheetWrites.Key))
                    {
                        WidenColumn(worksheet, sheetData, newColumn);

                        // An optional note of the used range, now one column short; Excel works it out again.
                        worksheet.RemoveAllChildren<SheetDimension>();
                    }

                    worksheet.Save();
                }

                RecalculateOnOpen(workbook);
            }

            return stream.ToArray();
        }
        catch (Exception exception) when (exception is not (TableFileException or OutOfMemoryException))
        {
            // The SDK's messages can quote cell text, so only the exception type is kept.
            throw new TableFileException($"Could not write the changes into {name} ({exception.GetType().Name}). Nothing was saved.");
        }
    }

    /// <summary>The worksheet with the given name.</summary>
    private static Worksheet Worksheet(string name, WorkbookPart workbook, string sheetName)
    {
        var sheet = workbook.Workbook.Sheets?.Elements<Sheet>().FirstOrDefault(s => s.Name?.Value == sheetName);
        if (sheet?.Id?.Value is not { } id || workbook.GetPartById(id) is not WorksheetPart worksheetPart)
        {
            throw new TableFileException($"Sheet {sheetName} in {name} could not be found to save changes. Nothing was saved.");
        }

        return worksheetPart.Worksheet;
    }

    /// <summary>Sets one cell, creating its row or cell element when the cell was never stored.</summary>
    private static void Set(string name, SheetData sheetData, Dictionary<int, Row> rows, FormattedStyles formattedStyles, CellWrite write)
    {
        if (!rows.TryGetValue(write.Row, out var row))
        {
            row = FindOrAddRow(name, sheetData, write.Row);
            rows.Add(write.Row, row);
        }

        var cell = FindOrAddCell(name, row, write.Row, write.Column);

        if (write.NumberFormatId is { } numberFormatId)
        {
            var baseStyle = cell.StyleIndex?.Value
                ?? (write.StyleFrom is { } neighbor ? FindCell(rows, neighbor.Row, neighbor.Column)?.StyleIndex?.Value : null);
            cell.StyleIndex = new UInt32Value(formattedStyles.IndexFor(baseStyle ?? 0, numberFormatId));
        }
        else if (write.StyleFrom is { } source)
        {
            var styleIndex = FindCell(rows, source.Row, source.Column)?.StyleIndex?.Value;
            cell.StyleIndex = styleIndex is { } index ? new UInt32Value(index) : null;
        }

        // Clears the old value (<v>, or <is> inline text) and type; formulas are refused before this point.
        cell.RemoveAllChildren();
        cell.DataType = null;

        switch (write.Value)
        {
            case null:
                break;
            case long number:
                cell.CellValue = new CellValue(number.ToString(CultureInfo.InvariantCulture));
                break;
            case double number:
                // "R" (round-trip) keeps every digit the double needs, so it reads back as the same number.
                cell.CellValue = new CellValue(number.ToString("R", CultureInfo.InvariantCulture));
                break;
            case DateTime date:
                // Excel stores dates as day numbers; the cell's date style makes them show as dates.
                cell.CellValue = new CellValue(date.ToOADate().ToString("R", CultureInfo.InvariantCulture));
                break;
            case string text:
                // Inline text needs no shared-string bookkeeping; Excel moves it to the shared table on its next save.
                cell.DataType = CellValues.InlineString;
                cell.InlineString = new InlineString(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
                break;
            default:
                throw new ArgumentException($"Unexpected value type {write.Value.GetType().Name}.", nameof(write));
        }
    }

    /// <summary>The row element with the given number, added in order when the row was never stored.</summary>
    private static Row FindOrAddRow(string name, SheetData sheetData, int rowNumber)
    {
        Row? after = null;
        foreach (var row in sheetData.Elements<Row>())
        {
            var index = row.RowIndex?.Value
                ?? throw new TableFileException($"{name} has rows without row numbers, which Masque can't edit safely. Nothing was saved; save it once in Excel and try again.");
            if (index == rowNumber)
            {
                return row;
            }

            if (index > rowNumber)
            {
                return sheetData.InsertBefore(new Row { RowIndex = (uint)rowNumber }, row);
            }

            after = row;
        }

        return after is null
            ? sheetData.PrependChild(new Row { RowIndex = (uint)rowNumber })
            : sheetData.InsertAfter(new Row { RowIndex = (uint)rowNumber }, after);
    }

    /// <summary>The cell element in the given column, added in order when the cell was never stored.</summary>
    private static Cell FindOrAddCell(string name, Row row, int rowNumber, int columnNumber)
    {
        var reference = Reference(rowNumber, columnNumber);
        foreach (var cell in row.Elements<Cell>())
        {
            var existing = cell.CellReference?.Value
                ?? throw new TableFileException($"{name} has cells without addresses, which Masque can't edit safely. Nothing was saved; save it once in Excel and try again.");
            var column = ColumnNumber(existing);
            if (column == columnNumber)
            {
                return cell;
            }

            if (column > columnNumber)
            {
                // "spans" is an optional hint of the row's first and last columns; dropped rather than kept stale.
                row.Spans = null;
                return row.InsertBefore(new Cell { CellReference = reference }, cell);
            }
        }

        row.Spans = null;
        return row.AppendChild(new Cell { CellReference = reference });
    }

    /// <summary>The cell element at a position, or null when it was never stored.</summary>
    private static Cell? FindCell(Dictionary<int, Row> rows, int rowNumber, int columnNumber)
    {
        var reference = Reference(rowNumber, columnNumber);
        return rows.GetValueOrDefault(rowNumber)?
            .Elements<Cell>().FirstOrDefault(cell => cell.CellReference?.Value == reference);
    }

    /// <summary>The sheet's rows by number, so writing a whole column doesn't search the sheet once per row.</summary>
    private static Dictionary<int, Row> IndexRows(string name, SheetData sheetData)
    {
        var rows = new Dictionary<int, Row>();
        foreach (var row in sheetData.Elements<Row>())
        {
            var index = row.RowIndex?.Value
                ?? throw new TableFileException($"{name} has rows without row numbers, which Masque can't edit safely. Nothing was saved; save it once in Excel and try again.");
            rows.TryAdd((int)index, row);
        }

        return rows;
    }

    /// <summary>
    /// Makes a column at least as wide as asked. Widths are stored as runs of columns ("5 to 12 are 9 wide"), so a run
    /// covering the column is split around it. A hidden or wide enough column is left alone.
    /// </summary>
    private static void WidenColumn(Worksheet worksheet, SheetData sheetData, ColumnWidth newColumn)
    {
        var number = (uint)newColumn.Column;
        var columns = worksheet.GetFirstChild<Columns>() ?? worksheet.InsertBefore(new Columns(), sheetData);
        var run = columns.Elements<Column>().FirstOrDefault(column => column.Min?.Value <= number && column.Max?.Value >= number);
        if (run is null)
        {
            var widened = new Column { Min = number, Max = number, Width = newColumn.Width, CustomWidth = true };
            var next = columns.Elements<Column>().FirstOrDefault(column => column.Min?.Value > number);
            if (next is null)
            {
                columns.AppendChild(widened);
            }
            else
            {
                columns.InsertBefore(widened, next);
            }

            return;
        }

        if (run.Hidden?.Value == true || run.Width?.Value >= newColumn.Width)
        {
            return;
        }

        if (run.Min!.Value < number)
        {
            var before = (Column)run.CloneNode(true);
            before.Max = number - 1;
            columns.InsertBefore(before, run);
        }

        if (run.Max!.Value > number)
        {
            var after = (Column)run.CloneNode(true);
            after.Min = number + 1;
            columns.InsertAfter(after, run);
        }

        run.Min = number;
        run.Max = number;
        run.Width = newColumn.Width;
        run.CustomWidth = true;
    }

    /// <summary>
    /// Asks Excel to recalculate every formula when the file is next opened, since formulas that use a changed cell
    /// still hold their old results in the file.
    /// </summary>
    private static void RecalculateOnOpen(WorkbookPart workbook)
    {
        workbook.Workbook.CalculationProperties ??= new CalculationProperties();
        workbook.Workbook.CalculationProperties.FullCalculationOnLoad = true;
        workbook.Workbook.Save();
    }

    /// <summary>An A1-style reference: column letters, then the row number ("C12").</summary>
    private static string Reference(int rowNumber, int columnNumber) => ColumnName(columnNumber) + rowNumber.ToString(CultureInfo.InvariantCulture);

    /// <summary>Column letters for a column number: 1 = A, 26 = Z, 27 = AA.</summary>
    private static string ColumnName(int columnNumber)
    {
        var letters = string.Empty;
        for (var remainingColumn = columnNumber; remainingColumn > 0; remainingColumn = (remainingColumn - 1) / 26)
        {
            letters = (char)('A' + ((remainingColumn - 1) % 26)) + letters;
        }

        return letters;
    }

    /// <summary>The column number of an A1-style reference, read from its leading letters.</summary>
    private static int ColumnNumber(string reference)
    {
        var number = 0;
        foreach (var character in reference.TakeWhile(char.IsAsciiLetter))
        {
            number = (number * 26) + (char.ToUpperInvariant(character) - 'A' + 1);
        }

        return number;
    }
}

/// <summary>
/// Finds or adds cell styles that differ from an existing one only in number format. Styles are only ever added at the
/// end of the workbook's list, so every existing cell's style number keeps its meaning.
/// </summary>
/// <param name="workbook">The workbook being edited.</param>
internal sealed class FormattedStyles(WorkbookPart workbook)
{
    private readonly Dictionary<(uint BaseStyle, uint NumberFormatId), uint> _indexes = [];

    /// <summary>The style number for a base style shown in a number format.</summary>
    /// <param name="baseStyle">An existing style's number.</param>
    /// <param name="numberFormatId">A built-in number format.</param>
    /// <returns>The style number to put on a cell.</returns>
    public uint IndexFor(uint baseStyle, uint numberFormatId)
    {
        if (_indexes.TryGetValue((baseStyle, numberFormatId), out var known))
        {
            return known;
        }

        var stylesheet = Stylesheet();
        var formats = stylesheet.CellFormats ??= new CellFormats(new CellFormat());
        var format = formats.Elements<CellFormat>().ElementAtOrDefault((int)baseStyle) is { } existing
            ? (CellFormat)existing.CloneNode(true)
            : new CellFormat();
        format.NumberFormatId = numberFormatId;
        format.ApplyNumberFormat = true;

        // Marks text typed with a leading apostrophe; it would be wrong on a date or number.
        format.QuotePrefix = null;

        formats.AppendChild(format);
        var count = (uint)formats.Elements<CellFormat>().Count();
        formats.Count = count;
        stylesheet.Save();

        _indexes.Add((baseStyle, numberFormatId), count - 1);
        return count - 1;
    }

    /// <summary>The workbook's styles, or the smallest valid set for a workbook written without any.</summary>
    private Stylesheet Stylesheet()
    {
        var part = workbook.WorkbookStylesPart ?? workbook.AddNewPart<WorkbookStylesPart>();
        return part.Stylesheet ??= new Stylesheet(
            new Fonts(new Font()) { Count = 1 },
            new Fills(new Fill(new PatternFill { PatternType = PatternValues.None }), new Fill(new PatternFill { PatternType = PatternValues.Gray125 })) { Count = 2 },
            new Borders(new Border()) { Count = 1 },
            new CellFormats(new CellFormat()) { Count = 1 });
    }
}
