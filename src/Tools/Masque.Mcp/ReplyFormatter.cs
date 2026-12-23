using System.Globalization;
using System.Text;
using Masque.Core;
using Masque.Core.Config;
using Masque.Core.Tables;
using Masque.Data;
using Masque.Data.Masking;

namespace Masque.Mcp;

/// <summary>
/// Writes tool replies as plain text and Markdown tables, which assistants read well. Only masked rows,
/// headers, categories, reasons, names, paths and counts are ever written.
/// </summary>
public static class ReplyFormatter
{
    /// <summary>Describes a source's tables and their column categories.</summary>
    /// <param name="source">The source's display name.</param>
    /// <param name="tables">Each table's config, reviewed or proposed.</param>
    /// <returns>The reply text.</returns>
    public static string Describe(string source, IReadOnlyList<TableConfig> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);

        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Source {source}: {Count(tables.Count, "table")}.");
        text.AppendLine("Query them with masque_query, using these table and column names.");

        foreach (var table in tables)
        {
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"{table.Table} ({(table.Config.IsReady ? "reviewed" : "needs review")}{FirstRowNote(table.Config)})");
            AppendColumns(text, table.Config);
        }

        var pendingTables = tables.Where(t => !t.Config.IsReady).ToList();
        if (pendingTables.Count > 0)
        {
            text.AppendLine();
            AppendReviewSteps(text, pendingTables);
        }

        return text.ToString();
    }

    /// <summary>Explains that tables need review before a query can return rows (or a fake copy be written).</summary>
    /// <param name="tables">The tables needing review.</param>
    /// <param name="outcome">What didn't happen, opening the reply.</param>
    /// <returns>The reply text.</returns>
    public static string NeedsReview(IReadOnlyList<TableConfig> tables, string outcome = "No rows returned")
    {
        ArgumentNullException.ThrowIfNull(tables);

        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"{outcome}: Masque has not yet been told which columns are sensitive in these tables.");
        foreach (var table in tables)
        {
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"{table.Table} (proposed{FirstRowNote(table.Config)})");
            AppendColumns(text, table.Config);
        }

        text.AppendLine();
        AppendReviewSteps(text, tables);
        return text.ToString();
    }

    /// <summary>Writes a masked result as a column legend and a Markdown table.</summary>
    /// <param name="source">The source's display name.</param>
    /// <param name="result">The masked result.</param>
    /// <returns>The reply text.</returns>
    public static string Result(string source, QueryTable result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{source}: {Count(result.Rows.Count, "row")}");
        text.AppendLine(result.Truncated
            ? $" (more rows exist; narrow the query or raise maxRows, up to {MasqueToolService.MaxRowsLimit})."
            : ".");

        if (result.Columns.Count == 0)
        {
            return text.ToString();
        }

        text.AppendLine("Masked values are consistent tokens: the same real value always gets the same token, so equal tokens mean equal values.");
        foreach (var column in result.Columns)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {column.Name}: {column.Type}, {Treatment(column.Action)} ({column.Reason})");
        }

        text.AppendLine();
        text.AppendLine(Row(result.Columns.Select(cell => cell.Name)));
        text.AppendLine(Row(result.Columns.Select(_ => "---")));
        foreach (var row in result.Rows)
        {
            text.AppendLine(Row(row));
        }

        return text.ToString();
    }

    /// <summary>Reports a write: how many rows changed and which files were saved. Names files, never data.</summary>
    /// <param name="source">The source's display name.</param>
    /// <param name="rowsChanged">The rows the statement changed.</param>
    /// <param name="saved">The files saved: sources replaced (with backups) or new copies.</param>
    /// <param name="copyRequested">Whether the call asked for a copy (saveAs), so an empty save can say why there's none.</param>
    /// <returns>The reply text.</returns>
    public static string Executed(string source, int rowsChanged, IReadOnlyList<SavedFile> saved, bool copyRequested = false)
    {
        ArgumentNullException.ThrowIfNull(saved);

        var text = new StringBuilder(
            string.Create(CultureInfo.InvariantCulture, $"{source}: {Count(Math.Max(rowsChanged, 0), "row")} changed."));
        foreach (var file in saved)
        {
            AppendSavedFile(text, file);
        }

        if (copyRequested && saved.Count == 0)
        {
            text.Append(" Nothing in the file changed, so no copy was saved.");
        }

        return text.ToString();
    }

    /// <summary>
    /// Reports an added column: how many rows it covers, the file saved, and whether a person must review the file's new
    /// config. Never the value.
    /// </summary>
    /// <param name="source">The source's display name.</param>
    /// <param name="plan">The column that was added.</param>
    /// <param name="rowCount">How many data rows the table has.</param>
    /// <param name="saved">The file saved.</param>
    /// <param name="config">The config for the new headers, or null when it couldn't be prepared.</param>
    /// <returns>The reply text.</returns>
    public static string ColumnAdded(string source, AddColumnPlan plan, int rowCount, SavedFile saved, TableConfig? config)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(saved);

        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture,
            $"{source}: added column {plan.Column.Header} to {plan.Table}, {Count(rowCount, "row")}."));
        AppendSavedFile(text, saved);
        text.AppendLine();
        if (config is null)
        {
            text.Append("The config for the new columns couldn't be prepared; Masque will ask for a full review when the file is next read.");
            return text.ToString();
        }

        if (config.Config.ReviewedByPerson)
        {
            text.Append("These columns were already reviewed, so the file is ready to query.");
            return text.ToString();
        }

        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture,
            $"The new column changes the table's config, so a person must review it. Unless this config existed before, only {plan.Column.Header} is new:");
        AppendColumns(text, config.Config);
        text.AppendLine();
        AppendReviewSteps(text, [config]);
        return text.ToString();
    }

    /// <summary>Reports a fake copy: where it is and how many values of each type were faked, never a value.</summary>
    /// <param name="source">The source's display name.</param>
    /// <param name="result">The copy's path and counts.</param>
    /// <returns>The reply text.</returns>
    public static string FakeCopied(string source, FakeCopyResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture,
            $"{source}: wrote a fake copy of {Count(result.RowCount, "row")} as {result.CopyPath}; the source was not changed."));
        if (result.FakedCellCounts.Count == 0)
        {
            text.Append(" No value needed faking.");
        }
        else
        {
            text.Append(" Faked: ");
            text.AppendJoin(", ", result.FakedCellCounts.OrderBy(entry => entry.Key.ToString(), StringComparer.Ordinal)
                .Select(entry => string.Create(CultureInfo.InvariantCulture, $"{entry.Key} {entry.Value}")));
            text.Append('.');
        }

        if (result.StrayValuesFaked > 0)
        {
            text.Append(CultureInfo.InvariantCulture,
                $" {Count(result.StrayValuesFaked, "value")} in kept columns looked sensitive and became sample text.");
        }

        text.Append(" Every other value is copied as it is.");
        return text.ToString();
    }

    /// <summary>Says in words what Masque did with a column's values.</summary>
    private static string Treatment(MaskAction action) => action switch
    {
        MaskAction.PassThrough => "real values (allowed raw)",
        MaskAction.Tokenize => "masked",
        MaskAction.CheckValues => "real values, any value that looks sensitive is masked",
        _ => "computed: numbers shown, text masked",
    };

    /// <summary>Why a table's columns are named by position, when they are.</summary>
    private static string FirstRowNote(MaskConfig config) => config.FirstRow switch
    {
        FirstRowKind.Unanswered => "; its first row may be data, so it isn't shown and columns are named by position",
        FirstRowKind.Data => "; no header row, so columns are named by position",
        _ => string.Empty,
    };

    private static void AppendColumns(StringBuilder text, MaskConfig config)
    {
        var width = config.Columns.Count == 0 ? 0 : config.Columns.Max(cell => cell.Header.Length);
        foreach (var column in config.Columns)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {column.Header.PadRight(width)}  {column.Category,-11}  {column.Reason}");
        }
    }

    private static void AppendSavedFile(StringBuilder text, SavedFile file)
    {
        if (file.CopiedFrom is not null)
        {
            text.Append(CultureInfo.InvariantCulture,
                $" Saved a copy as {file.Path}; {Path.GetFileName(file.CopiedFrom)} was not changed.");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture,
                $" Saved {file.Path}; its previous version is in {Path.GetFileName(file.BackupPath)} in the same folder.");
        }
    }

    private static void AppendReviewSteps(StringBuilder text, IReadOnlyCollection<TableConfig> tables)
    {
        var questions = tables.Where(table => table.Config.FirstRow == FirstRowKind.Unanswered).ToList();
        if (questions.Count > 0)
        {
            text.AppendLine("Masque can't tell whether the first row of these tables is column names or data. Ask the user to look at the file");
            text.AppendLine("themselves and set \"firstRow\" in the config to \"Data\" (there is no header row) or \"Headers\" (they are column names):");
            foreach (var table in questions)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  {table.Table}: {table.ConfigPath}");
            }

            text.AppendLine("With \"Data\", they review the categories below in the same file. With \"Headers\", Masque then shows the names for review.");
            text.AppendLine();
        }

        text.AppendLine("A person must review these before Masque returns rows. Ask the user to open each file below,");
        text.AppendLine($"check every column's category ({string.Join(", ", Enum.GetNames<SensitiveDataType>())}),");
        text.AppendLine("change any that are wrong, set \"reviewedByPerson\": true and save. Then run the query again.");
        text.AppendLine("Do not edit or confirm these files yourself: the review is the user's decision.");
        foreach (var table in tables)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {table.Table}: {table.ConfigPath}");
        }
    }

    /// <summary>One Markdown table row; pipes and line breaks inside cells are escaped so the table stays intact.</summary>
    private static string Row(IEnumerable<string?> cells) =>
        "| " + string.Join(" | ", cells.Select(cell => (cell ?? string.Empty)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal))) + " |";

    private static string Count(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");
}
