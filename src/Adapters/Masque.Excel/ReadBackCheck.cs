using Masque.Core.Tables;

namespace Masque.Excel;

/// <summary>
/// The last check before an Excel save is written: the new workbook is read back the same way Masque reads any
/// workbook, and every table must read exactly as intended (untouched cells as they were, changed cells as written).
/// Anything else, from a library quirk to a bug in Masque, refuses the save, so a damaged file is never written.
/// </summary>
internal static class ReadBackCheck
{
    /// <summary>Refuses a saved workbook that doesn't read back as the expected tables.</summary>
    /// <param name="name">The workbook's file name, for messages.</param>
    /// <param name="saved">The new workbook's content, not yet written to disk.</param>
    /// <param name="expected">Every table as it should now read, in workbook order.</param>
    /// <param name="firstColumns">
    /// Each table's first sheet column (1-based). Needed for tables without a header row, whose range can't be read back.
    /// </param>
    /// <exception cref="TableFileException">
    /// The workbook reads back differently. The message names the sheet, row and column, never a value.
    /// </exception>
    public static void Verify(string name, byte[] saved, IReadOnlyList<TableData> expected, IReadOnlyList<int>? firstColumns = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(expected);

        IReadOnlyList<SheetRows> actual;
        try
        {
            actual = ExcelWorkbook.ReadSheets(new MemoryStream(saved, writable: false), name);
        }
        catch (ExcelWorkbookException)
        {
            throw Refused(name, "it could not be read back");
        }

        if (actual.Count != expected.Count)
        {
            throw Refused(name, "it has a different number of sheets with data");
        }

        for (var i = 0; i < expected.Count; i++)
        {
            var sheet = expected[i].HasHeaderRow
                ? actual[i].WithHeaderRow()
                : actual[i].WithoutHeaderRow(firstColumns?[i] ?? 1, expected[i].Headers.Count);
            Compare(name, expected[i], sheet.Table);
        }
    }

    /// <summary>Compares one table: its name, headers, row count, then every cell.</summary>
    private static void Compare(string name, TableData expected, TableData actual)
    {
        var sheet = expected.Name;
        if (actual.Name != sheet || !actual.Headers.SequenceEqual(expected.Headers))
        {
            throw Refused(name, $"sheet {sheet} has different headers");
        }

        if (actual.Rows.Count != expected.Rows.Count)
        {
            throw Refused(name, $"sheet {sheet} has {actual.Rows.Count} rows instead of {expected.Rows.Count}");
        }

        for (var row = 0; row < expected.Rows.Count; row++)
        {
            for (var column = 0; column < expected.Headers.Count; column++)
            {
                if (Cell(actual.Rows[row], column) != Cell(expected.Rows[row], column))
                {
                    throw Refused(name, $"sheet {sheet}, table row {row + 1}, column {expected.Headers[column]}");
                }
            }
        }
    }

    /// <summary>A cell's text, with a short row's missing cells and empty text both meaning no value, as when a table is loaded.</summary>
    private static string? Cell(IReadOnlyList<string?> row, int column) =>
        column < row.Count && !string.IsNullOrEmpty(row[column]) ? row[column] : null;

    /// <summary>The refusal. <paramref name="location"/> holds sheet names, headers, positions and counts only.</summary>
    private static TableFileException Refused(string name, string location) =>
        new($"Masque checked the new {name} before saving and it didn't read back as intended ({location}). Nothing was saved; make this change in Excel.");
}
