using System.Data.Common;
using System.Text.Json;
using Masque.Core;
using Masque.Core.Config;
using Masque.Core.Detection;
using Masque.Core.Policy;
using Masque.Core.Query;
using Masque.Core.Tables;
using Masque.Csv;
using Masque.Data;
using Masque.Data.Masking;
using Masque.Excel;
using Masque.Sqlite;
using Masque.SqlServer;
using Masque.Vault;

namespace Masque.Mcp;

/// <summary>A tool's reply: the text the assistant sees, and whether it is an error.</summary>
/// <param name="Text">The reply text; never holds a real value from a masked column.</param>
/// <param name="IsError">Whether the call failed.</param>
public sealed record ToolReply(string Text, bool IsError);

/// <summary>A masked query result, ready to format.</summary>
/// <param name="Columns">How each column was masked.</param>
/// <param name="Rows">The masked values as text.</param>
/// <param name="Truncated">Whether more rows existed than were returned.</param>
public sealed record QueryTable(IReadOnlyList<ColumnMasking> Columns, IReadOnlyList<IReadOnlyList<string?>> Rows, bool Truncated);

/// <summary>
/// What the Masque MCP tools do, apart from the MCP plumbing: open a source, pass every statement through the
/// <see cref="MasqueGate"/> as the caller <see cref="Caller"/>, and turn the outcome into text. Errors become replies
/// that name the problem without quoting data.
/// </summary>
/// <remarks>
/// The tool itself is fully capable: what the assistant may see raw or write is decided by the Masque policy for
/// the <see cref="Caller"/> identity, and by the assistant's own permission settings, not by this class.
/// </remarks>
/// <param name="sources">Opens sources by name or path.</param>
/// <param name="gate">Checks statements and masks results.</param>
public sealed class MasqueToolService(ISourceResolver sources, MasqueGate gate) : IDisposable
{
    /// <summary>The caller name the policy sees for every tool call, so an administrator can set what assistants get.</summary>
    public const string Caller = "assistant";

    /// <summary>The most rows one query returns.</summary>
    public const int MaxRowsLimit = 1000;

    private readonly Lock _lock = new();

    /// <summary>Creates the service with explicit locations (used by tests).</summary>
    /// <param name="configFolder">Where table configs are saved.</param>
    /// <param name="vaultPath">The encrypted vault file.</param>
    /// <param name="sourcesPath">The sources.json file of named sources.</param>
    /// <param name="keyProtector">Protects the vault key.</param>
    /// <param name="policyPath">The user's policy file.</param>
    /// <param name="machinePolicyPath">The administrator's machine policy file, which wins over the user's.</param>
    /// <returns>The service.</returns>
    public static MasqueToolService Create(
        string configFolder, string vaultPath, string sourcesPath, IKeyProtector keyProtector, string policyPath, string machinePolicyPath)
    {
        var options = new MasqueOptions
        {
            Caller = new FixedCallerIdentityProvider(Caller),
            ConfigFolder = configFolder,
            VaultPath = vaultPath,
            KeyProtector = keyProtector,
            PolicyPath = policyPath,
            MachinePolicyPath = machinePolicyPath,
        };
        options.Dialects.Add(new SqliteDialect());
        options.Dialects.Add(new SqlServerDialect());

        // The fakes vault sits beside the token vault, so a test or a MASQUE_HOME folder keeps both together.
        options.FakesVaultPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(vaultPath))!, Path.GetFileName(MasquePaths.DefaultFakes));
        var configs = new ConfigStore(configFolder);
        var firstRows = new FirstRowReviewer(configs, new ConfigProposer(configs, ColumnClassifier.Default), ColumnClassifier.Default);
        return new MasqueToolService(new SourceResolver(new SourceCatalog(sourcesPath), firstRows), MasqueGate.Create(options));
    }

    /// <summary>Creates the service with the default locations under the Masque folder.</summary>
    /// <returns>The service.</returns>
    public static MasqueToolService CreateDefault() =>
        Create(MasquePaths.DefaultConfigs, MasquePaths.DefaultVault, MasquePaths.DefaultSources, KeyProtectors.ForCurrentPlatform(),
            MasquePaths.DefaultPolicy, MasquePaths.MachinePolicy);

    /// <summary>Lists a source's tables with each column's type; proposes configs for new tables.</summary>
    /// <param name="source">A named source, file or folder.</param>
    /// <returns>The reply.</returns>
    public ToolReply Describe(string source) => Guarded(() =>
    {
        using var opened = sources.Open(source);
        using var connection = gate.Wrap(opened.Connection, fileConfigs: opened.Files?.FileConfigs());
        return new ToolReply(ReplyFormatter.Describe(opened.Name, gate.DescribeTables(connection)), IsError: false);
    });

    /// <summary>Runs one SELECT and returns masked rows.</summary>
    /// <param name="source">A named source, file or folder.</param>
    /// <param name="sql">One SELECT statement.</param>
    /// <param name="maxRows">The most rows to return, 1 to <see cref="MaxRowsLimit"/>.</param>
    /// <param name="allowTypes">Raw types to allow for this query; narrows the policy, never widens it.</param>
    /// <param name="standards">Privacy standards to add to the policy's for this query; they can only mask more.</param>
    /// <returns>The reply.</returns>
    public ToolReply Query(
        string source, string sql, int maxRows, IReadOnlyList<string>? allowTypes = null, IReadOnlyList<string>? standards = null) => Guarded(() =>
    {
        // Check the SQL before loading anything, so a refused query costs nothing.
        if (AddColumnStatement.IsAlter(sql))
        {
            return Error($"masque_query runs SELECT statements only. To add a column to a CSV or Excel file, use masque_execute with {AddColumnStatement.Syntax}.");
        }

        if (SqlStatement.Parse(sql).Kind != StatementKind.Select)
        {
            return Error("masque_query runs SELECT statements only. Use masque_execute for INSERT, UPDATE or DELETE.");
        }

        var allowed = ParseTypes(allowTypes);
        var addedStandards = ParseNames<PrivacyStandard>(standards, "standards");
        using var opened = sources.Open(source);
        using var connection = gate.Wrap(opened.Connection, fileConfigs: opened.Files?.FileConfigs());
        using var command = (MaskingDbCommand)connection.CreateCommand();
        command.CommandText = sql;
        command.AllowedRawTypes = allowed;
        command.AdditionalStandards = addedStandards;

        try
        {
            using var reader = (MaskingDbDataReader)command.ExecuteReader();
            return new ToolReply(ReplyFormatter.Result(opened.Name, ReadAll(reader, Math.Clamp(maxRows, 1, MaxRowsLimit))), IsError: false);
        }
        catch (ReviewRequiredException exception)
        {
            return new ToolReply(ReplyFormatter.NeedsReview(exception.Pending), IsError: false);
        }
    });

    /// <summary>
    /// Runs one INSERT, UPDATE or DELETE, or adds a column to a CSV or Excel table (<see cref="AddColumnStatement"/>), if the policy lets the assistant write. On CSV or Excel data the write runs
    /// on an in-memory copy and is then saved: back to the files it changed, each with a backup of its previous
    /// version, or with <paramref name="saveAs"/> to a new file beside the source, which is left unchanged.
    /// </summary>
    /// <param name="source">A named source, a database, CSV or Excel file, or a folder of CSV and Excel files.</param>
    /// <param name="sql">One INSERT, UPDATE, DELETE or ALTER TABLE ... ADD COLUMN ... DEFAULT statement.</param>
    /// <param name="saveAs">
    /// Optional, for a single CSV or Excel file: the new file's name (or a path in the source's folder). It must not
    /// exist yet and must keep the source's extension.
    /// </param>
    /// <returns>The reply, with the number of rows changed and any files saved; never data.</returns>
    public ToolReply Execute(string source, string sql, string? saveAs = null) => Guarded(() =>
    {
        if (AddColumnStatement.IsAlter(sql))
        {
            return AddColumn(source, AddColumnStatement.Parse(sql), string.IsNullOrWhiteSpace(saveAs) ? null : saveAs.Trim());
        }

        if (SqlStatement.Parse(sql).Kind == StatementKind.Select)
        {
            return Error("masque_execute runs INSERT, UPDATE or DELETE only. Use masque_query for SELECT.");
        }

        var copyName = string.IsNullOrWhiteSpace(saveAs) ? null : saveAs.Trim();

        using var opened = sources.Open(source, writable: true);

        // Checked before the statement runs, so a database is never changed by a call that can't be honoured.
        if (copyName is not null && opened.Files is not { FileCount: 1 })
        {
            return Error(LoadedFiles.OneFileForSaveAs);
        }

        using var connection = gate.Wrap(opened.Connection, fileConfigs: opened.Files?.FileConfigs());
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        try
        {
            var changed = command.ExecuteNonQuery();
            var saved = opened.Files?.SaveChanges(copyName) ?? [];
            return new ToolReply(ReplyFormatter.Executed(opened.Name, changed, saved, copyRequested: copyName is not null), IsError: false);
        }
        catch (ReviewRequiredException exception)
        {
            return new ToolReply(ReplyFormatter.NeedsReview(exception.Pending), IsError: false);
        }
    });

    /// <summary>
    /// Writes a fake copy of one CSV or Excel file beside it: every value the privacy standards require masked becomes
    /// a realistic fake, the same real value always getting the same fake, and every other value is copied as it is.
    /// Needs reviewed configs, not write permission: the source is never changed and the copy never overwrites a file.
    /// </summary>
    /// <param name="source">A CSV or Excel file (or a named source that is one).</param>
    /// <param name="copyName">
    /// Optional: the copy's file name or a path in the source's folder, keeping the source's extension. Defaults to
    /// "&lt;name&gt;.fake&lt;extension&gt;".
    /// </param>
    /// <returns>The reply, with the copy's path and counts; never data.</returns>
    public ToolReply FakeCopy(string source, string? copyName = null) => Guarded(() =>
    {
        using var opened = sources.Open(source);
        if (opened.Files is not { SingleFile: { } file } files)
        {
            return Error("a fake copy is made of one CSV or Excel file; databases and folders aren't supported. Nothing was written.");
        }

        var copyPath = string.IsNullOrWhiteSpace(copyName) ? FakeCopyWriter.DefaultCopyPath(file.Path) : copyName.Trim();
        using var connection = gate.Wrap(opened.Connection, fileConfigs: opened.Files?.FileConfigs());
        try
        {
            var result = gate.WriteFakeCopy(connection, file, files.TableNamesFor(file), copyPath);
            return new ToolReply(ReplyFormatter.FakeCopied(opened.Name, result), IsError: false);
        }
        catch (ReviewRequiredException exception)
        {
            return new ToolReply(ReplyFormatter.NeedsReview(exception.Pending, "No copy written"), IsError: false);
        }
    });

    /// <inheritdoc />
    public void Dispose() => gate.Dispose();

    /// <summary>
    /// Adds a column to one table of a CSV or Excel source, saves it, and proposes the config its new headers need.
    /// Every check runs before anything is saved.
    /// </summary>
    private ToolReply AddColumn(string source, AddColumnStatement statement, string? copyName)
    {
        using var opened = sources.Open(source, writable: true);
        if (opened.Files is not { } files)
        {
            return Error("a column can be added only to a CSV or Excel file, not to a database. Nothing was changed.");
        }

        if (copyName is not null && files.FileCount != 1)
        {
            return Error(LoadedFiles.OneFileForSaveAs);
        }

        using var connection = gate.Wrap(opened.Connection, fileConfigs: opened.Files?.FileConfigs());
        try
        {
            var plan = gate.PlanAddColumn(connection, statement);
            var (savedFile, rowCount) = files.AddColumn(plan.Table, plan.Column, copyName);
            return new ToolReply(ReplyFormatter.ColumnAdded(opened.Name, plan, rowCount, savedFile, CarriedOverConfig(plan)), IsError: false);
        }
        catch (ReviewRequiredException exception)
        {
            return new ToolReply(ReplyFormatter.NeedsReview(exception.Pending, "No column added"), IsError: false);
        }
    }

    /// <summary>
    /// The new headers' config, or null when it can't be read or written. The file is saved by then, so that must not
    /// be reported as a failed change; the next call on the file proposes a config or names the problem.
    /// </summary>
    private TableConfig? CarriedOverConfig(AddColumnPlan plan)
    {
        try
        {
            return gate.CarryOverReview(plan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads up to <paramref name="maxRows"/> rows as text, noting whether more existed.</summary>
    private static QueryTable ReadAll(MaskingDbDataReader reader, int maxRows)
    {
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetMasking).ToList();
        var rows = new List<IReadOnlyList<string?>>();
        var truncated = false;

        while (reader.Read())
        {
            if (rows.Count >= maxRows)
            {
                truncated = true;
                break;
            }

            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => CellText.From(reader.GetValue(i))).ToList());
        }

        return new QueryTable(columns, rows, truncated);
    }

    /// <summary>Reads the assistant's allow list; an unknown name is an error so a typo isn't silently ignored.</summary>
    private static HashSet<SensitiveDataType>? ParseTypes(IReadOnlyList<string>? names) => ParseNames<SensitiveDataType>(names, "allowTypes");

    /// <summary>
    /// Reads a list of enum member names from the assistant (case ignored). An unknown name, or a bare number (which
    /// <see cref="Enum.TryParse{TEnum}(string?, bool, out TEnum)"/> would otherwise accept), is an error naming the
    /// valid choices, so a typo isn't silently ignored.
    /// </summary>
    /// <typeparam name="TEnum">The enum the names belong to.</typeparam>
    /// <param name="names">The names, or null.</param>
    /// <param name="parameterName">The tool parameter, for the error message.</param>
    /// <returns>The parsed members, or null when <paramref name="names"/> is null.</returns>
    private static HashSet<TEnum>? ParseNames<TEnum>(IReadOnlyList<string>? names, string parameterName)
        where TEnum : struct, Enum
    {
        if (names is null)
        {
            return null;
        }

        var members = new HashSet<TEnum>();
        foreach (var name in names)
        {
            if (name.All(char.IsDigit) || !Enum.TryParse<TEnum>(name, ignoreCase: true, out var member) || !Enum.IsDefined(member))
            {
                throw new QueryRejectedException(
                    $"Unknown value {name} in {parameterName}. Use any of: {string.Join(", ", Enum.GetNames<TEnum>())}.");
            }

            members.Add(member);
        }

        return members;
    }

    private static ToolReply Error(string message) => new($"Error: {message}", IsError: true);

    private ToolReply Guarded(Func<ToolReply> call)
    {
        lock (_lock)
        {
            try
            {
                return call();
            }
            catch (Exception exception) when (exception is QueryRejectedException or QueryFailedException or SourceException or PolicyException
                or CsvTableException or ExcelWorkbookException or TableFileException or VaultAccessException or TokenSpaceExhaustedException
                or PlatformNotSupportedException or NotSupportedException or FileNotFoundException or DirectoryNotFoundException
                or UnauthorizedAccessException)
            {
                // These messages are written to name files, tables, columns and causes, never data.
                return Error(exception.Message);
            }
            catch (DbException exception)
            {
                return Error($"the database reported error {exception.ErrorCode}. Details are hidden because they could include data.");
            }
            catch (JsonException)
            {
                return Error("a Masque config or sources file is not valid JSON. Fix the file and try again.");
            }
            catch (Exception exception)
            {
                // Unknown errors may carry data in their message, so only the type is shown.
                return Error($"unexpected {exception.GetType().Name}. Details are hidden so that no data is shown.");
            }
        }
    }
}
