using System.Text.Json;
using Masque.Core;
using Masque.Core.Config;
using Masque.Core.Detection;
using Masque.Core.Fakes;
using Masque.Core.Policy;
using Masque.Core.Tables;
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

        // Without a header row, the "headers" are real data, and printing them would leak it.
        if (sample.Headers.Any(ColumnClassifier.Default.LooksLikeSensitiveValue))
        {
            throw new CsvTableException(
                "The first row looks like data, not column headers. Add a header row and try again.");
        }

        var store = new ConfigStore(options.ConfigFolder);
        var proposer = new ConfigProposer(store, ColumnClassifier.CreateDefault());
        var config = proposer.LoadOrPropose(Path.GetFileName(options.InputPath), sample.Headers, sample.ColumnSamples).Config;
        var fingerprint = config.Fingerprint;

        WritePlan(output, options.InputPath, fingerprint, config);

        if (!config.ReviewedByPerson)
        {
            if (!options.Accept)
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
            return WriteFakeCopy(options, config, output, keyProtector);
        }

        var outputPath = options.OutputPath ?? CliOptions.DefaultOutputPath(options.InputPath);
        var categories = sample.Headers.Select(config.CategoryFor).ToList();

        using var vault = SqliteTokenVault.Open(options.VaultPath, keyProtector ?? KeyProtectors.ForCurrentPlatform());
        var tokenizer = Tokenizer.CreateDefault(vault, CryptoRandomSource.Shared);
        var rows = CsvTable.Mask(options.InputPath, outputPath, categories, tokenizer);

        output.WriteLine($"Masked {rows} rows: {outputPath}");
        return ExitCodes.Success;
    }

    /// <summary>
    /// Writes the fake copy. With no policy on the command line, every type any privacy standard masks is faked (fail
    /// closed). The token vault is opened too, so no fake can ever equal a token.
    /// </summary>
    private static int WriteFakeCopy(CliOptions options, MaskConfig config, TextWriter output, IKeyProtector? keyProtector)
    {
        var protector = keyProtector ?? KeyProtectors.ForCurrentPlatform();
        var file = CsvFile.Open(options.InputPath);
        var columnTypes = file.Tables.Select(table => (IReadOnlyList<SensitiveDataType>)[.. table.Headers.Select(config.CategoryFor)]).ToList();
        var copyPath = options.OutputPath ?? FakeCopyWriter.DefaultCopyPath(options.InputPath);

        using var tokenVault = SqliteTokenVault.Open(options.VaultPath, protector);
        using var fakesVault = SqliteTokenVault.Open(options.FakesPath ?? MasquePaths.DefaultFakes, protector);
        var maker = FakeMaker.CreateDefault(fakesVault, tokenVault, CryptoRandomSource.Shared, TimeProvider.System);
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
