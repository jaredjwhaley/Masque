using System.Globalization;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using Masque.Core.Tables;

namespace Masque.Excel;

/// <summary>
/// An Excel workbook read as tables (one per non-empty sheet), which can save changes back to the workbook. Only the
/// changed cells are set, so every other cell keeps its exact stored value, type and format, and formulas and other
/// sheets are kept. Every save is read back and checked before it is written. Saving is limited to .xlsx workbooks
/// without charts or pivot tables, which the Excel library can't be trusted to keep; anything it can't save safely is
/// refused before the file is touched.
/// </summary>
public sealed class ExcelFile : ITableFile
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss"];

    private readonly IReadOnlyList<SheetRows> _sheetRows;
    private readonly IReadOnlyList<SheetTable> _sheets;
    private readonly FileStamp _fileStamp;

    private ExcelFile(string path, IReadOnlyList<SheetRows> sheetRows, IReadOnlyList<SheetTable> sheets, FileStamp fileStamp)
    {
        Path = path;
        _sheetRows = sheetRows;
        _sheets = sheets;
        _fileStamp = fileStamp;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public IReadOnlyList<TableData> Tables => [.. _sheets.Select(sheet => sheet.Table)];

    /// <inheritdoc />
    public FileStamp Stamp => _fileStamp;

    /// <inheritdoc />
    public ITableFile WithoutHeaderRow(IReadOnlySet<int> tableIndexes)
    {
        ArgumentNullException.ThrowIfNull(tableIndexes);
        return new ExcelFile(Path, _sheetRows,
            [.. _sheets.Select((sheet, i) => tableIndexes.Contains(i) ? _sheetRows[i].WithoutHeaderRow() : sheet)], _fileStamp);
    }

    /// <summary>Reads a workbook, noting where each table sits on its sheet so a save can find the right cells.</summary>
    /// <param name="path">The workbook file (.xlsx, .xlsm, .xlsb or .xls; only .xlsx can be saved).</param>
    /// <returns>The workbook, read.</returns>
    /// <exception cref="ExcelWorkbookException">The file isn't a readable workbook.</exception>
    public static ExcelFile Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // Stamped before reading, so a change made while reading is caught at save time.
        var fileStamp = FileStamp.Of(path);
        var sheetRows = ExcelWorkbook.ReadSheets(path);
        return new ExcelFile(path, sheetRows, [.. sheetRows.Select(sheet => sheet.WithHeaderRow())], fileStamp);
    }

    /// <inheritdoc />
    public string Save(IReadOnlyList<TableChanges> changes)
    {
        var content = Build(changes);
        return FileReplacer.Replace(Path, _fileStamp, stream => stream.Write(content));
    }

    /// <inheritdoc />
    public string SaveCopy(IReadOnlyList<TableChanges> changes, string copyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(copyPath);

        var content = Build(changes);
        return FileCopyWriter.Write(Path, _fileStamp, copyPath, stream => stream.Write(content));
    }

    /// <summary>
    /// Builds the new workbook in memory from the workbook as it is on disk, after every check has passed, then reads it
    /// back to confirm it holds exactly what was intended. Nothing is written to disk here, so a refusal never leaves a
    /// half-changed file behind.
    /// </summary>
    /// <remarks>
    /// Updates alone are written straight into the sheet XML (<see cref="XlsxCellWriter"/>), so every other cell keeps
    /// its exact stored value. Added or deleted rows need cells and references shifted, which ClosedXML does well; but
    /// it rewrites every cell and rounds numbers to 15 significant digits, so that path is refused for workbooks holding
    /// numbers it would change (<see cref="NumberPrecisionCheck"/>).
    /// </remarks>
    private byte[] Build(IReadOnlyList<TableChanges> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count != _sheets.Count)
        {
            throw new ArgumentException("Give one set of changes per table, in table order.", nameof(changes));
        }

        var name = System.IO.Path.GetFileName(Path);
        var extension = System.IO.Path.GetExtension(Path);
        if (!string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            throw new TableFileException(
                $"Masque saves changes only to .xlsx workbooks, and {name} is {extension}. Save a copy as .xlsx in Excel and use that, or make this change in Excel.");
        }

        // The changes were worked out from the file as it was read, so they apply only to that file. (The writers check
        // again just before writing.)
        MasqueFileNames.EnsureUnchanged(Path, _fileStamp);
        var content = File.ReadAllBytes(Path);
        RefuseWhatTheLibraryMightDrop(name, content);

        byte[] saved;
        var tablePlans = new List<TablePlan>(changes.Count);
        using (var workbook = OpenWorkbook(name, content))
        {
            // ClosedXML reads the workbook to check for formulas and see which columns hold dates; it writes only when
            // rows are added or deleted.
            var sheets = _sheets.Select(sheet => workbook.Worksheet(sheet.Layout.SheetName)).ToList();
            for (var i = 0; i < changes.Count; i++)
            {
                RefuseFormulaUpdates(name, sheets[i], _sheets[i].Layout, changes[i]);
            }

            for (var i = 0; i < changes.Count; i++)
            {
                changes[i].EnsureColumnFits(_sheets[i].Table);
                tablePlans.Add(changes[i].AddedColumn is { } addedColumn
                    ? AddedColumnPlanner.Plan(name, workbook, sheets[i], _sheets[i], addedColumn)
                    : Plan(name, sheets[i], _sheets[i].Layout, changes[i]));
            }

            if (changes.Any(change => change.DeletedRows.Count > 0 || change.InsertedRows.Count > 0))
            {
                NumberPrecisionCheck.RefuseNumbersTheLibraryWouldRound(name, content);
                for (var i = 0; i < changes.Count; i++)
                {
                    ApplyWithLibrary(sheets[i], _sheets[i], changes[i], tablePlans[i]);
                }

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                saved = stream.ToArray();
            }
            else
            {
                saved = XlsxCellWriter.Write(name, content, [.. tablePlans.SelectMany(tablePlan => tablePlan.Updates)],
                    [.. tablePlans.Select(tablePlan => tablePlan.NewColumnWidth).OfType<ColumnWidth>()]);
            }
        }

        ReadBackCheck.Verify(name, saved, [.. _sheets.Select((sheet, i) => Expected(sheet.Table, changes[i], tablePlans[i]))],
            [.. _sheets.Select(sheet => sheet.Layout.FirstColumn)]);
        return saved;
    }

    /// <summary>
    /// Works out exactly what a change writes: where each updated cell sits on the sheet, and every value as it will be
    /// stored (an ISO date into a date column becomes a date). Nothing is changed here.
    /// </summary>
    private static TablePlan Plan(string name, IXLWorksheet sheet, SheetLayout layout, TableChanges change)
    {
        var updates = change.Updates.Select(update =>
        {
            var row = layout.DataRows[update.Row];
            var column = layout.FirstColumn + update.Column;
            var cell = sheet.Cell(row, column);
            var kind = KindSource(sheet, layout, cell);
            var value = Resolve(name, layout.SheetName, update.Value, kind.DataType);

            // A date written into a blank cell takes the style of the column's dates, so it shows as a date too.
            (int Row, int Column)? styleFrom = value is DateTime && !kind.Address.Equals(cell.Address)
                ? (kind.Address.RowNumber, kind.Address.ColumnNumber)
                : null;
            return new CellWrite(layout.SheetName, row, column, value, styleFrom);
        }).ToList();

        // An inserted row's cells take their kind from the table's last row, the row they go below.
        var last = layout.DataRows.Count > 0 ? layout.DataRows[^1] : layout.HeaderRow;
        var inserted = change.InsertedRows
            .Select(values => (IReadOnlyList<object?>)[.. values.Select((value, column) =>
                Resolve(name, layout.SheetName, value, sheet.Cell(last, layout.FirstColumn + column).DataType))])
            .ToList();

        return new TablePlan(updates, inserted);
    }

    /// <summary>
    /// A changed value as it will be stored: numbers, text and null as they are, except that an ISO date written where
    /// the column holds dates becomes a date (dates are read as ISO text).
    /// </summary>
    /// <exception cref="TableFileException">The value is a number Excel can't store (infinity or not-a-number).</exception>
    private static object? Resolve(string name, string sheetName, object? value, XLDataType kind) => value switch
    {
        null or long => value,
        double number when !double.IsFinite(number) => throw new TableFileException(
            $"A changed cell on sheet {sheetName} in {name} holds a number Excel can't store (infinity or not-a-number). Nothing was saved."),
        double => value,
        string text when kind == XLDataType.DateTime
            && DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) => date,
        string => value,
        _ => throw new ArgumentException($"Unexpected value type {value.GetType().Name}.", nameof(value)),
    };

    /// <summary>
    /// Applies a change through ClosedXML, for changes that add or delete rows: sets updated cells, adds inserted rows
    /// below the table, then removes deleted rows from the bottom up.
    /// </summary>
    private static void ApplyWithLibrary(IXLWorksheet sheet, SheetTable table, TableChanges change, TablePlan tablePlan)
    {
        if (change.IsEmpty)
        {
            return;
        }

        var layout = table.Layout;
        var lastColumn = layout.FirstColumn + table.Table.Headers.Count - 1;

        foreach (var update in tablePlan.Updates)
        {
            SetValue(sheet.Cell(update.Row, update.Column), update.Value);
        }

        if (tablePlan.Inserted.Count > 0)
        {
            // New rows go right below the table, shifting only the table's columns, so content beside it stays put.
            var last = layout.DataRows.Count > 0 ? layout.DataRows[^1] : layout.HeaderRow;
            sheet.Range(last, layout.FirstColumn, last, lastColumn).InsertRowsBelow(tablePlan.Inserted.Count);
            for (var i = 0; i < tablePlan.Inserted.Count; i++)
            {
                var values = tablePlan.Inserted[i];
                for (var column = 0; column < values.Count; column++)
                {
                    SetValue(sheet.Cell(last + 1 + i, layout.FirstColumn + column), values[column]);
                }
            }
        }

        foreach (var row in change.DeletedRows.Select(i => layout.DataRows[i]).OrderDescending())
        {
            sheet.Range(row, layout.FirstColumn, row, lastColumn).Delete(XLShiftDeletedCells.ShiftCellsUp);
        }
    }

    /// <summary>Sets a ClosedXML cell from a resolved value (see <see cref="Resolve"/>); null empties it.</summary>
    private static void SetValue(IXLCell cell, object? value)
    {
        switch (value)
        {
            case null:
                cell.Clear(XLClearOptions.Contents);
                break;
            case long number:
                cell.Value = number;
                break;
            case double number:
                cell.Value = number;
                break;
            case DateTime date:
                cell.Value = date;
                break;
            case string text:
                cell.Value = text;
                break;
            default:
                throw new ArgumentException($"Unexpected value type {value.GetType().Name}.", nameof(value));
        }
    }

    /// <summary>
    /// A table as it should read once the change is saved: updated cells as written, deleted rows gone, inserted rows
    /// added, and (as the reader does) rows left with no value at all skipped.
    /// </summary>
    private static TableData Expected(TableData table, TableChanges change, TablePlan tablePlan)
    {
        var width = table.Headers.Count;
        var rows = table.Rows.Select(row => Padded(row, width)).ToList();
        if (change.AddedColumn is { } addedColumn)
        {
            var addedText = CellText.From(tablePlan.AddedValue);
            return table with
            {
                Headers = [.. table.Headers, addedColumn.Header],
                Rows = [.. rows.Select(row => (IReadOnlyList<string?>)[.. row, addedText])],
            };
        }

        for (var i = 0; i < change.Updates.Count; i++)
        {
            var update = change.Updates[i];
            rows[update.Row][update.Column] = CellText.From(tablePlan.Updates[i].Value);
        }

        var deleted = change.DeletedRows.ToHashSet();
        var inserted = tablePlan.Inserted.Select(values => Padded([.. values.Select(CellText.From)], width));
        var expected = rows.Where((_, i) => !deleted.Contains(i))
            .Concat(inserted)
            .Where(row => row.Any(cell => !string.IsNullOrWhiteSpace(cell)))
            .Select(row => (IReadOnlyList<string?>)row)
            .ToList();
        return table with { Rows = expected };
    }

    /// <summary>A copy of a row, cut or padded with nulls to the table's width.</summary>
    private static string?[] Padded(IReadOnlyList<string?> row, int width) =>
        [.. Enumerable.Range(0, width).Select(i => i < row.Count ? row[i] : null)];

    /// <summary>
    /// The cell that shows what kind of value a cell's column holds: the cell itself, or when it is blank, the first
    /// non-blank cell of its column in the table (so a date written into a blank date cell stays a date).
    /// </summary>
    private static IXLCell KindSource(IXLWorksheet sheet, SheetLayout layout, IXLCell cell)
    {
        if (!cell.IsEmpty())
        {
            return cell;
        }

        var column = cell.Address.ColumnNumber;
        return layout.DataRows.Select(row => sheet.Cell(row, column)).FirstOrDefault(other => !other.IsEmpty()) ?? cell;
    }

    /// <summary>Refuses a change that would overwrite a formula with a value.</summary>
    private static void RefuseFormulaUpdates(string name, IXLWorksheet sheet, SheetLayout layout, TableChanges change)
    {
        foreach (var update in change.Updates)
        {
            var cell = sheet.Cell(layout.DataRows[update.Row], layout.FirstColumn + update.Column);
            if (cell.HasFormula)
            {
                throw new TableFileException(
                    $"Cell {cell.Address.ToStringRelative()} on sheet {layout.SheetName} in {name} holds a formula, which Masque won't overwrite with a value. Nothing was saved; change the formula in Excel.");
            }
        }
    }

    /// <summary>Refuses workbooks with parts the Excel library doesn't fully support and could drop on save.</summary>
    private static void RefuseWhatTheLibraryMightDrop(string name, byte[] content)
    {
        using var stream = new MemoryStream(content, writable: false);
        using var document = SpreadsheetDocument.Open(stream, isEditable: false);
        var workbook = document.WorkbookPart;
        if (workbook is null)
        {
            return;
        }

        var hasCharts = workbook.ChartsheetParts.Any()
            || workbook.WorksheetParts.Any(sheet => sheet.DrawingsPart?.ChartParts.Any() == true);
        var hasPivotTables = workbook.PivotTableCacheDefinitionParts.Any()
            || workbook.WorksheetParts.Any(sheet => sheet.PivotTableParts.Any());

        if (hasCharts || hasPivotTables)
        {
            var unsupportedFeatures = (hasCharts, hasPivotTables) switch
            {
                (true, true) => "charts and pivot tables",
                (true, false) => "charts",
                _ => "pivot tables",
            };

            throw new TableFileException(
                $"{name} has {unsupportedFeatures}, which Masque's Excel library might not keep when saving. Nothing was saved; make this change in Excel, or keep the data in a workbook without them.");
        }
    }

    /// <summary>Opens the workbook in ClosedXML, hiding the library's messages, which can quote cell text.</summary>
    private static XLWorkbook OpenWorkbook(string name, byte[] content)
    {
        try
        {
            return new XLWorkbook(new MemoryStream(content, writable: false));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The library's messages can quote cell text, so only the exception type is kept.
            throw new TableFileException($"Could not open {name} to save changes ({exception.GetType().Name}). Nothing was saved.");
        }
    }
}

/// <summary>What one table's change writes, with every value resolved as it will be stored.</summary>
/// <param name="Updates">One write per updated cell, in the same order as the change's updates.</param>
/// <param name="Inserted">The inserted rows' values, resolved.</param>
/// <param name="AddedValue">An added column's value as stored, or null.</param>
/// <param name="NewColumnWidth">An added column's width, or null when no column is added.</param>
internal sealed record TablePlan(
    IReadOnlyList<CellWrite> Updates, IReadOnlyList<IReadOnlyList<object?>> Inserted, object? AddedValue = null, ColumnWidth? NewColumnWidth = null);
