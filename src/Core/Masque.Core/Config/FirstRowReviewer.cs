using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Masque.Core.Detection;
using Masque.Core.Tables;

namespace Masque.Core.Config;

/// <summary>A file read the right way for each table, with the configs already found on the way.</summary>
/// <param name="File">The file; tables whose first row is or may be data are read without a header row.</param>
/// <param name="Configs">One entry per table: its config, or null when the first row was plainly column names.</param>
public sealed record ReviewedFile(ITableFile File, IReadOnlyList<TableConfig?> Configs);

/// <summary>
/// Settles whether a file's first row is column names or data. When it may be data (<see cref="HeaderRow.MayBeData"/>)
/// the columns get neutral names, and the question is saved in a config for a person to answer. Shared by every way of
/// reading files, so they all ask the same question and take the same answer.
/// </summary>
/// <remarks>
/// "Data" is remembered for files like this one: same folder, same file name apart from its digits (so next week's date
/// still matches), same sheet, and the same number and detected types of columns. All of that goes into the config's
/// fingerprint, so anything else gets a question of its own. "Headers" applies only to the exact file asked about, then is
/// kept with those headers' own config.
/// </remarks>
/// <param name="store">Where configs are saved.</param>
/// <param name="proposer">Proposes the config for confirmed headers.</param>
/// <param name="classifier">Classifies the columns of a table without headers.</param>
public sealed class FirstRowReviewer(ConfigStore store, ConfigProposer proposer, ColumnClassifier classifier)
{
    /// <summary>Rows looked at to judge the first row and detect column types.</summary>
    public const int SampleRows = 500;

    /// <summary>Whether a person must say what the first row is: it may be data, and nobody has confirmed these names.</summary>
    /// <param name="firstRow">The first row, as written.</param>
    /// <param name="columnNames">The same cells as configs know them; the same as <paramref name="firstRow"/> unless renamed on loading.</param>
    /// <param name="columnSamples">Values from the rows below, per column.</param>
    /// <returns><see langword="true"/> when the first row must not be shown.</returns>
    public bool IsInDoubt(IReadOnlyList<string> firstRow, IReadOnlyList<string> columnNames, IReadOnlyList<IReadOnlyList<string?>> columnSamples) =>
        HeaderRow.MayBeData(firstRow, columnSamples) && ConfirmedHeaders(columnNames) is null;

    /// <summary>Checks every table's first row, asking about the ones in doubt.</summary>
    /// <param name="file">The file, read with a header row in every table.</param>
    /// <param name="columnNames">Gives a table's column names as configs know them; null when they are used as written.</param>
    /// <returns>The file to use from here on, and the configs found.</returns>
    public ReviewedFile Review(ITableFile file, Func<TableData, IReadOnlyList<string>>? columnNames = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        columnNames ??= table => table.Headers;

        var configs = new TableConfig?[file.Tables.Count];
        var inDoubt = new HashSet<int>();
        for (var i = 0; i < configs.Length; i++)
        {
            var table = file.Tables[i];
            if (HeaderRow.MayBeData(table.Headers, table.ColumnSamples(SampleRows)))
            {
                configs[i] = ConfirmedHeaders(columnNames(table)) is { } confirmed ? Located(table, confirmed) : null;
                if (configs[i] is null)
                {
                    inDoubt.Add(i);
                }
            }
        }

        if (inDoubt.Count == 0)
        {
            return new ReviewedFile(file, configs);
        }

        var withoutHeaders = file.WithoutHeaderRow(inDoubt);
        foreach (var i in inDoubt.ToList())
        {
            var question = Ask(file, withoutHeaders.Tables[i]);
            if (question.FirstRow == FirstRowKind.Headers)
            {
                inDoubt.Remove(i);
                configs[i] = ConfirmHeaders(file.Tables[i], columnNames(file.Tables[i]));
            }
            else
            {
                configs[i] = Located(file.Tables[i], question);
            }
        }

        // Read again only when an answer moved a table back to having headers.
        return new ReviewedFile(inDoubt.Count == 0 ? file : file.WithoutHeaderRow(inDoubt), configs);
    }

    /// <summary>The config for these headers, if a person reviewed it or said they are headers.</summary>
    private MaskConfig? ConfirmedHeaders(IReadOnlyList<string> columnNames) =>
        store.Load(SchemaFingerprint.Compute(columnNames)) is { } config && (config.ReviewedByPerson || config.FirstRow == FirstRowKind.Headers)
            ? config
            : null;

    /// <summary>
    /// The saved question about a table, asked now if it is new. An answer of "Headers" about another file is dropped and
    /// the question put again, since it says nothing about this file's first row.
    /// </summary>
    private MaskConfig Ask(ITableFile file, TableData table)
    {
        var plans = table.ColumnSamples(SampleRows).Select((samples, i) => classifier.Classify(i, table.Headers[i], samples)).ToList();
        var fingerprint = Fingerprint(file.Path, table.Name, plans.Select(plan => plan.Category));
        var askedAbout = Identify(file, table);

        var saved = store.Load(fingerprint);
        if (saved?.FirstRow == FirstRowKind.Data || (saved is not null && saved.FirstRowFile == askedAbout))
        {
            return saved.FirstRow is null ? Save(saved with { FirstRow = FirstRowKind.Unanswered }) : saved;
        }

        var question = saved ?? new MaskConfig(fingerprint, ReviewedByPerson: false,
            [.. plans.Select(plan => new ColumnRule(plan.Header, plan.Category, plan.ReviewReason))]);
        return Save(question with { ReviewedByPerson = false, FirstRow = FirstRowKind.Unanswered, FirstRowFile = askedAbout });
    }

    /// <summary>Records on the headers' own config that a person confirmed them. Their categories still need a review.</summary>
    private TableConfig ConfirmHeaders(TableData table, IReadOnlyList<string> columnNames)
    {
        var proposed = proposer.LoadOrPropose(table.Name, columnNames, table.ColumnSamples(SampleRows));
        return proposed with { Config = Save(proposed.Config with { FirstRow = FirstRowKind.Headers }) };
    }

    /// <summary>Saves a config and hands it back.</summary>
    private MaskConfig Save(MaskConfig config)
    {
        store.Save(config);
        return config;
    }

    /// <summary>A config with where it is saved.</summary>
    private TableConfig Located(TableData table, MaskConfig config) => new(table.Name, store.PathFor(config.Fingerprint), config);

    /// <summary>
    /// The fingerprint of a table without headers. It is made of the folder, names and types only, never of cell values.
    /// </summary>
    private static string Fingerprint(string path, string tableName, IEnumerable<SensitiveDataType> columnTypes)
    {
        var fullPath = Path.GetFullPath(path);
        var fileName = Path.GetFileNameWithoutExtension(fullPath);
        string[] parts =
        [
            "no header row",
            Path.GetDirectoryName(fullPath) ?? string.Empty,
            string.Concat(fileName.Where(character => !char.IsDigit(character))) + Path.GetExtension(fullPath),

            // A CSV table is named after its file. A sheet's own name counts in full, or "Sheet1" could answer for "Sheet2".
            tableName == fileName ? string.Empty : tableName,
            .. columnTypes.Select(type => type.ToString()),
        ];

        // No part can hold a line break: Windows paths and Excel sheet names don't allow one.
        var identity = string.Join('\n', parts).ToUpperInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
    }

    /// <summary>Names the exact file and sheet a question is about, readable for the person answering it.</summary>
    private static string Identify(ITableFile file, TableData table) => string.Create(CultureInfo.InvariantCulture,
        $"{Path.GetFileName(file.Path)}, {table.Name}, {file.Stamp.Length} bytes, saved {file.Stamp.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss.fffffff} UTC");
}
