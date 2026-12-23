using System.Text.Json;
using Masque.Core;
using Masque.Core.Config;
using Masque.Core.Detection;
using Masque.Core.Fakes;
using Masque.Core.Policy;
using Masque.Core.Tables;
using Masque.Core.Vault;
using Masque.Csv;
using Masque.Vault;

namespace Masque.Cli;

/// <summary>
/// The masque command. Rule for everything printed here: headers, categories, paths and counts only, never a
/// data value, because the output may be read by an AI assistant.
/// </summary>
public static class MasqueCli
{
    /// <summary>Runs the command.</summary>
    /// <param name="arguments">The command-line arguments.</param>
    /// <param name="output">Normal output.</param>
    /// <param name="error">Error output.</param>
    /// <param name="keyProtector">Vault key protection; null uses the OS secret store. Tests pass a fake.</param>
    /// <returns>One of <see cref="ExitCodes"/>.</returns>
    public static int Run(IReadOnlyList<string> arguments, TextWriter output, TextWriter error, IKeyProtector? keyProtector = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (CliOptions.IsHelp(arguments))
        {
            output.WriteLine(CliOptions.Usage);
            return ExitCodes.Success;
        }

        if (!CliOptions.TryParse(arguments, out var options, out var message))
        {
            error.WriteLine(message);
            error.WriteLine();
            error.WriteLine(CliOptions.Usage);
            return ExitCodes.Usage;
        }

        try
        {
            return Mask(options!, output, keyProtector);
        }
        catch (Exception exception) when (exception is CsvTableException or VaultAccessException or PlatformNotSupportedException
            or TokenSpaceExhaustedException or TableFileException or IOException or UnauthorizedAccessException or JsonException)
        {
            // These messages are written to name files, rows and causes, never data.
            error.WriteLine($"Error: {exception.Message}");
            return ExitCodes.Error;
        }
        catch (Exception exception)
        {
            // Unknown errors may carry data in their message, so only the type is shown.
            error.WriteLine($"Unexpected error ({exception.GetType().Name}). Details are hidden so that no data is printed.");
            return ExitCodes.Error;
        }
    }

    private static int Mask(CliOptions options, TextWriter output, IKeyProtector? keyProtector)
    {
        if (!File.Exists(options.InputPath))
        {
            throw new FileNotFoundException($"File not found: {options.InputPath}");
        }

        var sample = CsvTable.ReadSample(options.InputPath);

        var store = new ConfigStore(options.ConfigFolder);
        var proposer = new ConfigProposer(store, ColumnClassifier.Default);
        var firstRows = new FirstRowReviewer(store, proposer, ColumnClassifier.Default);

        // Without a header row the "headers" are real data, and printing them would leak it. So a doubtful first row is
        // settled first, on the whole file, and printed only once a person has said it holds column names.
        var wasInDoubt = firstRows.IsInDoubt(sample.Headers, sample.Headers, sample.ColumnSamples);
        var reviewed = wasInDoubt ? firstRows.Review(CsvFile.Open(options.InputPath)) : null;
        var table = reviewed?.File.Tables[0];
        var headers = table?.Headers ?? sample.Headers;
        var hasHeaderRow = table?.HasHeaderRow ?? true;
        var config = (reviewed?.Configs[0] ?? proposer.LoadOrPropose(Path.GetFileName(options.InputPath), sample.Headers, sample.ColumnSamples)).Config;
        var fingerprint = config.Fingerprint;

        WritePlan(output, options.InputPath, fingerprint, config);

        if (config.FirstRow == FirstRowKind.Unanswered)
        {
            WriteFirstRowQuestion(output, store.PathFor(fingerprint));
            return ExitCodes.NeedsReview;
        }

        if (!config.ReviewedByPerson)
        {
            // Names shown for the first time on this run can't have been reviewed yet, whatever --accept says.
            var namesAreNew = wasInDoubt && hasHeaderRow;
            if (!options.Accept || namesAreNew)
            {
                output.WriteLine();
                output.WriteLine("This is a new set of columns. Review the proposed categories in:");
                output.WriteLine($"  {store.PathFor(fingerprint)}");
                output.WriteLine($"Change any category if needed ({string.Join(", ", Enum.GetNames<SensitiveDataType>())}),");
                output.WriteLine("then run the same command again with --accept.");
                return ExitCodes.NeedsReview;
            }

            config = config with { ReviewedByPerson = true };
            store.Save(config);
            output.WriteLine("Config saved as reviewed (reviewedByPerson: true); files with these columns run without stopping from now on.");
        }

        if (options.Fake)
        {
            return WriteFakeCopy(options, reviewed?.File ?? CsvFile.Open(options.InputPath), config, output, keyProtector);
        }

        var outputPath = options.OutputPath ?? CliOptions.DefaultOutputPath(options.InputPath);
        var categories = headers.Select(config.CategoryFor).ToList();

        using var vault = SqliteTokenVault.Open(options.VaultPath, keyProtector ?? KeyProtectors.ForCurrentPlatform());
        var tokenizer = Tokenizer.CreateDefault(new CachingTokenVault(vault), CryptoRandomSource.Shared);
        var rows = CsvTable.Mask(options.InputPath, outputPath, categories, tokenizer, hasHeaderRow);

        output.WriteLine($"Masked {rows} rows: {outputPath}");
        return ExitCodes.Success;
    }

    /// <summary>
    /// Writes the fake copy. With no policy on the command line, every type any privacy standard masks is faked (fail
    /// closed). The token vault is opened too, so no fake can ever equal a token.
    /// </summary>
    private static int WriteFakeCopy(CliOptions options, ITableFile file, MaskConfig config, TextWriter output, IKeyProtector? keyProtector)
    {
        var protector = keyProtector ?? KeyProtectors.ForCurrentPlatform();
        var columnTypes = file.Tables.Select(table => (IReadOnlyList<SensitiveDataType>)[.. table.Headers.Select(config.CategoryFor)]).ToList();
        var copyPath = CopyPath(options);

        using var tokenVault = SqliteTokenVault.Open(options.VaultPath, protector);
        using var fakesVault = SqliteTokenVault.Open(options.FakesPath ?? MasquePaths.DefaultFakes, protector);
        var maker = FakeMaker.CreateDefault(new CachingTokenVault(fakesVault), tokenVault, CryptoRandomSource.Shared, TimeProvider.System);
        var result = new FakeCopyWriter(maker, ColumnClassifier.Default).Write(file, columnTypes, MaskingRequirements.Strictest, copyPath);

        var counts = result.FakedCellCounts.OrderBy(entry => entry.Key.ToString(), StringComparer.Ordinal).Select(entry => $"{entry.Key} {entry.Value}");
        output.WriteLine($"Wrote a fake copy of {result.RowCount} rows: {result.CopyPath}");
        output.WriteLine(result.FakedCellCounts.Count == 0 ? "No value needed faking." : $"Faked: {string.Join(", ", counts)}.");
        if (result.StrayValuesFaked > 0)
        {
            output.WriteLine($"{result.StrayValuesFaked} values in kept columns looked sensitive and became sample text.");
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The copy's path. The copy writer reads a relative path from the source's folder, but on a command line it means
    /// the current folder, so paths with a folder in them are made full here. A bare --out name stays beside the input.
    /// </summary>
    private static string CopyPath(CliOptions options)
    {
        if (options.OutputPath is null)
        {
            return FakeCopyWriter.DefaultCopyPath(Path.GetFullPath(options.InputPath));
        }

        var isBareName = string.IsNullOrEmpty(Path.GetDirectoryName(options.OutputPath));
        return isBareName ? options.OutputPath : Path.GetFullPath(options.OutputPath);
    }

    /// <summary>Asks the person what the first row is, without printing it.</summary>
    private static void WriteFirstRowQuestion(TextWriter output, string configPath)
    {
        output.WriteLine();
        output.WriteLine("The first row may be data rather than column names, so it isn't shown and columns are named by position.");
        output.WriteLine("Open the CSV file yourself to check, then set \"firstRow\" in this config:");
        output.WriteLine($"  {configPath}");
        output.WriteLine("  \"Data\"     there is no header row. Check the categories above, then run again with --accept.");
        output.WriteLine("  \"Headers\"  the row is column names. Run again to see and review them.");
        output.WriteLine("--accept alone doesn't answer this.");
    }

    private static void WritePlan(TextWriter output, string inputPath, string fingerprint, MaskConfig config)
    {
        output.WriteLine($"Columns in {Path.GetFileName(inputPath)} (shape {fingerprint}, {(config.ReviewedByPerson ? "reviewed" : "proposed")}):");

        var width = config.Columns.Count == 0 ? 0 : config.Columns.Max(c => c.Header.Length);
        foreach (var column in config.Columns)
        {
            output.WriteLine($"  {column.Header.PadRight(width)}  {column.Category,-11}  {column.Reason}");
        }
    }
}
