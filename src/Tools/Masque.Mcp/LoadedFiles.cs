using Masque.Core.Config;
using Masque.Core.Tables;
using Masque.Sqlite;
using Microsoft.Data.Sqlite;

namespace Masque.Mcp;

/// <summary>A file that a write was saved to: either the source itself (with a backup) or a new copy of it.</summary>
/// <param name="Path">The file written.</param>
/// <param name="BackupPath">When the source was replaced: the backup holding its previous version. Null for a copy.</param>
/// <param name="CopiedFrom">When a copy was written: the source it was made from, left unchanged. Null otherwise.</param>
public sealed record SavedFile(string Path, string? BackupPath, string? CopiedFrom = null);

/// <summary>One loaded table and where it came from.</summary>
/// <param name="File">The file it was read from.</param>
/// <param name="Index">Its position among that file's tables.</param>
/// <param name="Table">The table as loaded (possibly renamed, as tables from a folder are).</param>
/// <param name="Config">The config found while checking its first row, or null when that row was plainly column names.</param>
public sealed record LoadedTable(ITableFile File, int Index, TableData Table, TableConfig? Config = null);

/// <summary>
/// CSV and Excel files loaded into one writable in-memory copy. After a write to the copy, <see cref="SaveChanges"/>
/// works out what changed and saves it to the files the changed tables came from.
/// </summary>
public sealed class LoadedFiles
{
    /// <summary>Why saveAs needs a single file; shared with the tool's up-front check.</summary>
    internal const string OneFileForSaveAs =
        "saveAs works only when the source is one CSV or Excel file, since one copy name can't stand for several files or a database. Nothing was changed.";

    private readonly SqliteConnection _connection;
    private readonly IReadOnlyList<LoadedTable> _tables;

    /// <summary>Loads the tables into a new in-memory copy.</summary>
    /// <param name="tables">Every table to load, in load order, with the file each came from.</param>
    /// <param name="writable">Whether the copy accepts writes; a read-only copy still knows its files.</param>
    public LoadedFiles(IReadOnlyList<LoadedTable> tables, bool writable = true)
    {
        ArgumentNullException.ThrowIfNull(tables);
        _tables = tables;
        _connection = SqliteSources.LoadTables(tables.Select(t => t.Table), writable);
    }

    /// <summary>The in-memory copy. Its owner (the <see cref="OpenedSource"/>) disposes it.</summary>
    public SqliteConnection Connection => _connection;

    /// <summary>The configs found while checking first rows, by table name in <see cref="Connection"/>.</summary>
    /// <returns>One entry for each table that has one.</returns>
    public IReadOnlyDictionary<string, TableConfig> FileConfigs()
    {
        var names = SqliteSources.TableNames([.. _tables.Select(t => t.Table)]);
        return _tables.Select((table, i) => (Name: names[i], table.Config))
            .Where(entry => entry.Config is not null)
            .ToDictionary(entry => entry.Name, entry => entry.Config!, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The one file the tables came from, or <see langword="null"/> when they came from several.</summary>
    public ITableFile? SingleFile => FileCount == 1 ? _tables[0].File : null;

    /// <summary>
    /// For each of <paramref name="file"/>'s tables in order, its name in <see cref="Connection"/>, or null for a table
    /// that wasn't loaded.
    /// </summary>
    /// <param name="file">One of the loaded files.</param>
    /// <returns>One entry per table in the file.</returns>
    public IReadOnlyList<string?> TableNamesFor(ITableFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        var sqlNames = SqliteSources.TableNames([.. _tables.Select(t => t.Table)]);
        var names = new string?[file.Tables.Count];
        for (var i = 0; i < _tables.Count; i++)
        {
            if (ReferenceEquals(_tables[i].File, file))
            {
                names[_tables[i].Index] = sqlNames[i];
            }
        }

        return names;
    }

    /// <summary>How many files the tables came from (a folder can hold several).</summary>
    public int FileCount => _tables.Select(t => t.File).Distinct().Count();

    /// <summary>
    /// Saves every change made to the in-memory copy, leaving files with no changes alone: back to each changed file
    /// (with a backup), or, when <paramref name="saveAs"/> is given, to a new file beside the one source file.
    /// </summary>
    /// <param name="saveAs">The new file's name or path, in the source's folder; null to save to the source.</param>
    /// <returns>The files saved; empty when nothing changed.</returns>
    /// <exception cref="TableFileException">
    /// A change can't be saved, or <paramref name="saveAs"/> is given for tables from several files. No file is changed.
    /// </exception>
    public IReadOnlyList<SavedFile> SaveChanges(string? saveAs = null)
    {
        if (saveAs is not null && FileCount != 1)
        {
            throw new TableFileException(OneFileForSaveAs);
        }

        var changes = SqliteSources.ReadChanges(_connection, [.. _tables.Select(t => t.Table)]);

        var saved = new List<SavedFile>();
        foreach (var file in _tables.Select(t => t.File).Distinct())
        {
            var perTable = file.Tables.Select(_ => TableChanges.None).ToArray();
            for (var i = 0; i < _tables.Count; i++)
            {
                if (ReferenceEquals(_tables[i].File, file))
                {
                    perTable[_tables[i].Index] = changes[i];
                }
            }

            if (perTable.Any(change => !change.IsEmpty))
            {
                saved.Add(saveAs is null
                    ? new SavedFile(file.Path, file.Save(perTable))
                    : new SavedFile(file.SaveCopy(perTable, saveAs), BackupPath: null, CopiedFrom: file.Path));
            }
        }

        return saved;
    }

    /// <summary>
    /// Adds a column to one table and saves its file: over the original with a backup, or as a copy.
    /// </summary>
    /// <param name="tableName">The table's name in <see cref="Connection"/>.</param>
    /// <param name="column">The new column.</param>
    /// <param name="saveAs">The copy's name, or null to save over the file.</param>
    /// <returns>The saved file, and how many rows have data and so belong to the column.</returns>
    /// <exception cref="TableFileException">The file can't take the column; nothing was saved.</exception>
    public (SavedFile File, int RowCount) AddColumn(string tableName, AddedColumn column, string? saveAs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentNullException.ThrowIfNull(column);
        if (saveAs is not null && FileCount != 1)
        {
            throw new TableFileException(OneFileForSaveAs);
        }

        var tableNames = SqliteSources.TableNames([.. _tables.Select(t => t.Table)]);
        var position = tableNames.ToList().FindIndex(name => string.Equals(name, tableName, StringComparison.OrdinalIgnoreCase));
        if (position < 0)
        {
            throw new ArgumentException("No loaded table has that name.", nameof(tableName));
        }

        var (file, tableIndex, table, _) = _tables[position];
        var perTable = file.Tables.Select(_ => TableChanges.None).ToArray();
        perTable[tableIndex] = TableChanges.None with { AddedColumn = column };

        var savedFile = saveAs is null
            ? new SavedFile(file.Path, file.Save(perTable))
            : new SavedFile(file.SaveCopy(perTable, saveAs), BackupPath: null, CopiedFrom: file.Path);
        return (savedFile, table.Rows.Count(row => row.Take(table.Headers.Count).Any(cell => !string.IsNullOrWhiteSpace(cell))));
    }
}
