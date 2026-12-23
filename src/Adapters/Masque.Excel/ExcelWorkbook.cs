using System.Text;
using ExcelDataReader;
using Masque.Core.Tables;

namespace Masque.Excel;

/// <summary>
/// The workbook could not be read. The message names the file and the kind of failure but never cell
/// contents, and no inner exception is attached, so it is safe to show an AI assistant.
/// </summary>
/// <param name="message">What went wrong, free of data.</param>
public sealed class ExcelWorkbookException(string message) : Exception(message);

/// <summary>
/// Reads Excel workbooks (.xlsx, .xlsm, .xlsb and legacy .xls) as tables, one per non-empty worksheet.
/// The first non-blank row of a sheet is its header; the table's columns run from the header's first non-blank cell
/// to its last, and blank rows are skipped.
/// </summary>
public static class ExcelWorkbook
{
    /// <summary>File extensions this reader opens.</summary>
    public static readonly IReadOnlySet<string> Extensions =
        new HashSet<string>([".xlsx", ".xlsm", ".xlsb", ".xls"], StringComparer.OrdinalIgnoreCase);

    static ExcelWorkbook()
    {
        // Legacy .xls files use Windows code pages, which .NET only knows after this provider is registered.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Reads every non-empty worksheet.</summary>
    /// <param name="path">The workbook file.</param>
    /// <returns>One table per sheet that has a header row, named after the sheet, in workbook order.</returns>
    /// <exception cref="ExcelWorkbookException">The file isn't a readable workbook (damaged, encrypted or another format).</exception>
    public static IReadOnlyList<TableData> ReadTables(string path) => [.. ReadSheets(path).Select(sheet => sheet.WithHeaderRow().Table)];

    /// <summary>Reads the non-blank rows of every non-empty worksheet, with where they sit on the sheet.</summary>
    /// <param name="path">The workbook file.</param>
    /// <returns>One entry per sheet that isn't blank, in workbook order.</returns>
    /// <exception cref="ExcelWorkbookException">The file isn't a readable workbook.</exception>
    internal static IReadOnlyList<SheetRows> ReadSheets(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return ReadAll(stream);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or FileNotFoundException or DirectoryNotFoundException
            or UnauthorizedAccessException))
        {
            throw Unreadable(Path.GetFileName(path), exception);
        }
    }

    /// <summary>Reads every non-empty worksheet of a workbook held in memory (a save about to be written, say).</summary>
    /// <param name="stream">The workbook's content.</param>
    /// <param name="name">The file name to use in messages.</param>
    /// <returns>One entry per sheet that isn't blank, in workbook order.</returns>
    /// <exception cref="ExcelWorkbookException">The content isn't a readable workbook.</exception>
    internal static IReadOnlyList<SheetRows> ReadSheets(Stream stream, string name)
    {
        ArgumentNullException.ThrowIfNull(stream);

        try
        {
            return ReadAll(stream);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw Unreadable(name, exception);
        }
    }

    /// <summary>Reads every sheet of an open workbook stream.</summary>
    private static List<SheetRows> ReadAll(Stream stream)
    {
        using var reader = ExcelReaderFactory.CreateReader(stream);

        var sheets = new List<SheetRows>();
        do
        {
            var sheet = ReadSheet(reader);
            if (sheet is not null)
            {
                sheets.Add(sheet);
            }
        }
        while (reader.NextResult());

        return sheets;
    }

    /// <summary>The error for a workbook that can't be read. The library's messages can quote cell text, so only the exception type is kept.</summary>
    private static ExcelWorkbookException Unreadable(string name, Exception exception) =>
        new($"Could not read {name} as an Excel workbook ({exception.GetType().Name}). " +
            "Check that it is a valid, unencrypted .xlsx, .xlsm, .xlsb or .xls file.");

    /// <summary>Reads the current sheet, or returns null when it has no non-blank row.</summary>
    private static SheetRows? ReadSheet(IExcelDataReader reader)
    {
        var rows = new List<SheetRow>();

        // The reader returns every row from the top of the sheet, blank ones included, so counting reads gives the
        // sheet row number (1-based, as Excel shows it).
        for (var rowNumber = 1; reader.Read(); rowNumber++)
        {
            var cells = Enumerable.Range(0, reader.FieldCount).Select(i => CellText.From(reader.GetValue(i))).ToList();
            if (!cells.All(string.IsNullOrWhiteSpace))
            {
                rows.Add(new SheetRow(rowNumber, cells));
            }
        }

        return rows.Count == 0 ? null : new SheetRows(reader.Name, rows);
    }
}

/// <summary>One row of a worksheet.</summary>
/// <param name="Number">Its sheet row number (1-based).</param>
/// <param name="Cells">Its cells as text, from column A.</param>
internal sealed record SheetRow(int Number, IReadOnlyList<string?> Cells);

/// <summary>A worksheet's non-blank rows, before deciding whether the first is a header.</summary>
/// <param name="Name">The worksheet's name.</param>
/// <param name="Rows">Its rows from the top; at least one.</param>
internal sealed record SheetRows(string Name, IReadOnlyList<SheetRow> Rows)
{
    /// <summary>
    /// The sheet as a table named by its first row. The table runs from that row's first non-blank cell to its last;
    /// cells outside it have no column name and are left out.
    /// </summary>
    /// <returns>The table and where it sits.</returns>
    public SheetTable WithHeaderRow()
    {
        var header = Rows[0];
        var (firstColumnIndex, width) = Span([header]);
        var headers = Slice(header, firstColumnIndex, width).Select(cell => cell?.Trim() ?? string.Empty).ToList();
        return Build(headers, hasHeaderRow: true, header.Number, Rows.Skip(1), firstColumnIndex);
    }

    /// <summary>The sheet as a table with no header row, as wide as its widest rows reach.</summary>
    /// <returns>The table and where it sits.</returns>
    public SheetTable WithoutHeaderRow()
    {
        var (firstColumnIndex, width) = Span(Rows);
        return WithoutHeaderRow(firstColumnIndex + 1, width);
    }

    /// <summary>
    /// The sheet as a table with no header row in a known range, for reading back a change that may have emptied its
    /// outer cells.
    /// </summary>
    /// <param name="firstColumn">The table's first sheet column (1-based).</param>
    /// <param name="width">How many columns it has.</param>
    /// <returns>The table and where it sits.</returns>
    public SheetTable WithoutHeaderRow(int firstColumn, int width) =>
        Build(HeaderRow.PositionNames(width), hasHeaderRow: false, headerRowNumber: 0, Rows, firstColumn - 1);

    /// <summary>Cuts the data rows to the table's columns, dropping rows with nothing there.</summary>
    private SheetTable Build(IReadOnlyList<string> headers, bool hasHeaderRow, int headerRowNumber, IEnumerable<SheetRow> dataRows, int firstColumnIndex)
    {
        var rows = new List<IReadOnlyList<string?>>();
        var rowNumbers = new List<int>();
        foreach (var dataRow in dataRows)
        {
            var row = Slice(dataRow, firstColumnIndex, headers.Count);
            if (row.Any(cell => !string.IsNullOrWhiteSpace(cell)))
            {
                rows.Add(row);
                rowNumbers.Add(dataRow.Number);
            }
        }

        return new SheetTable(
            new TableData(Name, headers, rows) { HasHeaderRow = hasHeaderRow },
            new SheetLayout(Name, headerRowNumber, firstColumnIndex + 1, rowNumbers));
    }

    /// <summary>The columns from the first non-blank cell of any of the rows to the last.</summary>
    private static (int FirstColumnIndex, int Width) Span(IReadOnlyList<SheetRow> rows)
    {
        var first = rows.Min(row => row.Cells.TakeWhile(string.IsNullOrWhiteSpace).Count());
        var last = rows.Max(row => row.Cells.Count - row.Cells.Reverse().TakeWhile(string.IsNullOrWhiteSpace).Count());
        return (first, last - first);
    }

    private static List<string?> Slice(SheetRow row, int firstColumnIndex, int width) => [.. row.Cells.Skip(firstColumnIndex).Take(width)];
}

/// <summary>Where a table sits on its worksheet, so changes to it can be written to the right cells.</summary>
/// <param name="SheetName">The worksheet's name.</param>
/// <param name="HeaderRow">The header's sheet row number (1-based), or 0 when the table has no header row.</param>
/// <param name="FirstColumn">The sheet column number (1-based, A = 1) of the table's first column.</param>
/// <param name="DataRows">The sheet row number of each data row, in table order.</param>
internal sealed record SheetLayout(string SheetName, int HeaderRow, int FirstColumn, IReadOnlyList<int> DataRows);

/// <summary>A worksheet read as a table, with its layout.</summary>
/// <param name="Table">The table.</param>
/// <param name="Layout">Where it sits on the sheet.</param>
internal sealed record SheetTable(TableData Table, SheetLayout Layout);
