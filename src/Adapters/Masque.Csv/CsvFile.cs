using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Masque.Core.Tables;

namespace Masque.Csv;

/// <summary>
/// A CSV file read as one table, which can save changes back to the file. Saving keeps the delimiter, byte order
/// mark, line endings and the exact text of every cell that didn't change; it rewrites quoting where a field needs it
/// and drops blank lines, as any CSV writer would.
/// </summary>
public sealed class CsvFile : ITableFile
{
    private readonly TableData _table;
    private readonly string _delimiter;
    private readonly bool _hasByteOrderMark;
    private readonly string _newLine;
    private readonly FileStamp _fileStamp;

    private CsvFile(string path, TableData table, string delimiter, bool hasByteOrderMark, string newLine, FileStamp fileStamp)
    {
        Path = path;
        _table = table;
        _delimiter = delimiter;
        _hasByteOrderMark = hasByteOrderMark;
        _newLine = newLine;
        _fileStamp = fileStamp;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public IReadOnlyList<TableData> Tables => [_table];

    /// <inheritdoc />
    public FileStamp Stamp => _fileStamp;

    /// <inheritdoc />
    public ITableFile WithoutHeaderRow(IReadOnlySet<int> tableIndexes)
    {
        ArgumentNullException.ThrowIfNull(tableIndexes);
        if (!tableIndexes.Contains(0) || !_table.HasHeaderRow)
        {
            return this;
        }

        // The widest row sets the width: without a header, the first row is no more likely to be complete than any other.
        List<IReadOnlyList<string?>> rows = [[.. _table.Headers], .. _table.Rows];
        var table = new TableData(_table.Name, HeaderRow.PositionNames(rows.Max(row => row.Count)), rows) { HasHeaderRow = false };
        return new CsvFile(Path, table, _delimiter, _hasByteOrderMark, _newLine, _fileStamp);
    }

    /// <summary>Reads a CSV file, noting how it is written so a save can match it.</summary>
    /// <param name="path">The CSV file.</param>
    /// <returns>The file, read.</returns>
    /// <exception cref="CsvTableException">The file is empty or badly quoted.</exception>
    public static CsvFile Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // Stamped before reading, so a change made while reading is caught at save time.
        var fileStamp = FileStamp.Of(path);
        var table = CsvTable.ReadTable(path, out var delimiter);
        return new CsvFile(path, table, delimiter, CsvTable.HasUtf8ByteOrderMark(path), DetectNewLine(path), fileStamp);
    }

    /// <inheritdoc />
    public string Save(IReadOnlyList<TableChanges> changes)
    {
        var rows = Apply(OnlyChanges(changes));
        return FileReplacer.Replace(Path, _fileStamp, stream => Write(stream, HeadersAfter(changes[0]), rows));
    }

    /// <inheritdoc />
    public string SaveCopy(IReadOnlyList<TableChanges> changes, string copyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(copyPath);

        var rows = Apply(OnlyChanges(changes));
        return FileCopyWriter.Write(Path, _fileStamp, copyPath, stream => Write(stream, HeadersAfter(changes[0]), rows));
    }

    /// <summary>The one table's changes; a CSV file holds a single table.</summary>
    private static TableChanges OnlyChanges(IReadOnlyList<TableChanges> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count != 1)
        {
            throw new ArgumentException("A CSV file holds one table, so it takes one set of changes.", nameof(changes));
        }

        return changes[0];
    }

    /// <summary>The file's rows after the changes: updated cells, deleted rows dropped, inserted rows at the end.</summary>
    private List<string?[]> Apply(TableChanges change)
    {
        change.EnsureColumnFits(_table);
        if (change.AddedColumn is { } addedColumn)
        {
            return [.. _table.Rows.Select((row, i) => WithAddedCell(row, i, Text(addedColumn.Value)))];
        }

        var rows = _table.Rows.Select(row => row.ToArray()).ToList();

        foreach (var update in change.Updates)
        {
            var row = rows[update.Row];
            if (update.Column >= row.Length)
            {
                // A short row gets the missing cells before the changed one.
                Array.Resize(ref row, update.Column + 1);
                rows[update.Row] = row;
            }

            row[update.Column] = Text(update.Value);
        }

        var deleted = change.DeletedRows.ToHashSet();
        var keptRows = rows.Where((_, i) => !deleted.Contains(i)).ToList();
        keptRows.AddRange(change.InsertedRows.Select(values => values.Select(Text).ToArray()));
        return keptRows;
    }

    /// <summary>The header row after a change.</summary>
    private string?[] HeadersAfter(TableChanges change) =>
        change.AddedColumn is { } addedColumn ? [.. _table.Headers, addedColumn.Header] : [.. _table.Headers];

    /// <summary>
    /// A row with a new last cell, filled out first when it is short so the value sits under its header. A row with no
    /// values at all gets a blank.
    /// </summary>
    private string?[] WithAddedCell(IReadOnlyList<string?> row, int rowIndex, string value)
    {
        var width = _table.Headers.Count;
        if (row.Skip(width).Any(cell => !string.IsNullOrWhiteSpace(cell)))
        {
            throw new TableFileException(
                $"Data row {rowIndex + 1} in {System.IO.Path.GetFileName(Path)} has more cells than the header, so a new column would mix with them. Nothing was saved; fix that row first.");
        }

        var cells = new string?[width + 1];
        for (var i = 0; i < Math.Min(width, row.Count); i++)
        {
            cells[i] = row[i];
        }

        cells[width] = cells.Any(cell => !string.IsNullOrWhiteSpace(cell)) ? value : string.Empty;
        return cells;
    }

    private void Write(Stream stream, string?[] headers, IReadOnlyList<string?[]> rows)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(_hasByteOrderMark), leaveOpen: true);
        using var csvWriter = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = _delimiter,
            NewLine = _newLine,
        });

        foreach (var row in _table.HasHeaderRow ? rows.Prepend(headers) : rows)
        {
            foreach (var field in row)
            {
                csvWriter.WriteField(field ?? string.Empty);
            }

            csvWriter.NextRecord();
        }
    }

    /// <summary>A changed value as CSV text: numbers in invariant form, null as a blank.</summary>
    private static string Text(object? value) => CellText.From(value) ?? string.Empty;

    /// <summary>The line ending the file uses, judged from its first line; files without one get "\n".</summary>
    private static string DetectNewLine(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        int current;
        var previous = -1;
        while ((current = reader.Read()) != -1)
        {
            if (current == '\n')
            {
                return previous == '\r' ? "\r\n" : "\n";
            }

            previous = current;
        }

        return "\n";
    }
}
