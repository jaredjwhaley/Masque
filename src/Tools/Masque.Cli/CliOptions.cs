using Masque.Core;

namespace Masque.Cli;

/// <summary>Process exit codes, so scripts and AI assistants can tell outcomes apart.</summary>
public static class ExitCodes
{
    /// <summary>The masked copy was written (or help was shown).</summary>
    public const int Success = 0;

    /// <summary>Something went wrong; the message says what.</summary>
    public const int Error = 1;

    /// <summary>A new file shape needs a person to review its proposed column categories.</summary>
    public const int NeedsReview = 2;

    /// <summary>The command line was wrong.</summary>
    public const int Usage = 64;
}

/// <summary>Parsed command-line options.</summary>
/// <param name="InputPath">The CSV file to mask.</param>
/// <param name="OutputPath">Where to write the masked copy; null means next to the input.</param>
/// <param name="Accept">Mark a proposed column config as reviewed by a person and continue.</param>
/// <param name="VaultPath">The vault file.</param>
/// <param name="ConfigFolder">The folder of saved column configs.</param>
/// <param name="Fake">Write a fake copy (realistic fakes) instead of a masked copy (tokens).</param>
/// <param name="FakesPath">The fakes vault, used with <paramref name="Fake"/>.</param>
public sealed record CliOptions(
    string InputPath, string? OutputPath, bool Accept, string VaultPath, string ConfigFolder, bool Fake = false, string? FakesPath = null)
{
    /// <summary>Help text shown for --help and after a usage error.</summary>
    public static string Usage { get; } = $"""
        Usage: masque <file.csv> [options]

        De-identifies a CSV file on this computer. Writes <file>.masque.csv with every
        sensitive value replaced by a fake token; the same real value always gets the
        same token. No data value is ever printed.

        The first time Masque sees a new set of columns, it proposes a category for each
        one and stops so you can review the saved config. Run again with --accept once
        you have reviewed it; files with the same columns then run without stopping.

        With --fake, writes <file>.fake.csv instead: every sensitive value becomes a
        realistic fake that passes format checks (SSNs start with 9, phones are 555-01xx,
        emails end in .invalid), for test and UAT systems. Every type any privacy
        standard masks is faked; amounts, codes and pay dates are copied as they are.
        The same real value always gets the same fake. An existing copy is never
        overwritten.

        Options:
          --out <path>      Where to write the copy (default: <file>.masque.csv, or <file>.fake.csv)
          --accept          Mark the proposed config as reviewed and continue
          --fake            Write a fake copy instead of a masked copy
          --fakes <path>    Fakes vault for --fake (default: {MasquePaths.DefaultFakes})
          --vault <path>    Token vault (default: {MasquePaths.DefaultVault})
          --configs <dir>   Saved column configs (default: {MasquePaths.DefaultConfigs})
          -h, --help        Show this help

        Exit codes: 0 done, 1 error, 2 review needed, 64 bad arguments.
        """;

    /// <summary>True when the arguments ask for help.</summary>
    /// <param name="arguments">The command-line arguments.</param>
    /// <returns>Whether --help or -h is present.</returns>
    public static bool IsHelp(IReadOnlyList<string> arguments) => arguments.Any(argument => argument is "--help" or "-h");

    /// <summary>The default output path: the input's name with ".masque" before the extension.</summary>
    /// <param name="inputPath">The input file.</param>
    /// <returns>For "data.csv", "data.masque.csv" in the same folder.</returns>
    public static string DefaultOutputPath(string inputPath)
    {
        var folder = Path.GetDirectoryName(inputPath) ?? string.Empty;
        return Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(inputPath)}.masque{Path.GetExtension(inputPath)}");
    }

    /// <summary>Parses the command line.</summary>
    /// <param name="arguments">The command-line arguments.</param>
    /// <param name="options">The options, when parsing succeeds.</param>
    /// <param name="error">What was wrong, when parsing fails.</param>
    /// <returns>Whether the arguments were valid.</returns>
    public static bool TryParse(IReadOnlyList<string> arguments, out CliOptions? options, out string? error)
    {
        options = null;
        string? input = null, output = null, vault = null, configs = null, fakes = null;
        var accept = false;
        var fake = false;

        for (var argumentIndex = 0; argumentIndex < arguments.Count; argumentIndex++)
        {
            var argument = arguments[argumentIndex];
            switch (argument)
            {
                case "--accept":
                    accept = true;
                    break;
                case "--fake":
                    fake = true;
                    break;
                case "--out" or "--vault" or "--configs" or "--fakes":
                    if (argumentIndex + 1 >= arguments.Count)
                    {
                        error = $"{argument} needs a value.";
                        return false;
                    }

                    var value = arguments[++argumentIndex];
                    if (argument == "--out") output = value;
                    else if (argument == "--vault") vault = value;
                    else if (argument == "--fakes") fakes = value;
                    else configs = value;
                    break;
                case not null when argument.StartsWith('-'):
                    error = $"Unknown option {argument}.";
                    return false;
                default:
                    if (input is not null)
                    {
                        error = "Give one input file at a time.";
                        return false;
                    }

                    input = argument;
                    break;
            }
        }

        if (input is null)
        {
            error = "No input file given.";
            return false;
        }

        options = new CliOptions(input, output, accept, vault ?? MasquePaths.DefaultVault, configs ?? MasquePaths.DefaultConfigs,
            fake, fakes ?? MasquePaths.DefaultFakes);
        error = null;
        return true;
    }
}
