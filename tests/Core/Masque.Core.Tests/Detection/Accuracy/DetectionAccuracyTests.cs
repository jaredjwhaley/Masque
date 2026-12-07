using System.Globalization;
using System.Text;
using Masque.Core.Detection;

namespace Masque.Core.Tests.Detection.Accuracy;

/// <summary>
/// Measures how well the default <see cref="ColumnClassifier"/> labels the columns in <c>DetectionCorpus.txt</c> and
/// writes a Markdown report (<c>DetectionAccuracy.md</c> beside the test assembly). The report is the measurement;
/// the assertions only guard what must never get worse.
/// </summary>
public class DetectionAccuracyTests
{
    private const string CorpusFileName = "DetectionCorpus.txt";
    private const string ReportFileName = "DetectionAccuracy.md";

    /// <summary>One labeled column from the corpus.</summary>
    private sealed record LabeledColumn(SensitiveDataType Expected, string Header, IReadOnlyList<string> Samples);

    /// <summary>One labeled column with the type the classifier chose.</summary>
    private sealed record ScoredColumn(LabeledColumn Column, SensitiveDataType Predicted)
    {
        public bool IsExact => Predicted == Column.Expected;

        // Right group counts parts of one group as close enough: City labeled Address is a near miss, not a leak.
        public bool IsRightGroup => Predicted.GroupOf() == Column.Expected.GroupOf();

        // A leak: the column should be masked but the classifier lets it through raw. The one error that matters most.
        public bool IsLeak => Column.Expected.IsSensitive() && !Predicted.IsSensitive();

        // Over-masking: the column could pass through but gets masked. Safe, but it hides data the caller could see.
        public bool IsOverMasked => !Column.Expected.IsSensitive() && Predicted.IsSensitive();
    }

    /// <summary>
    /// Scores every corpus row, writes the report, and checks the corpus loaded. Leaks are listed in the report;
    /// <see cref="Corpus_HasNoUnexpectedLeaks"/> is the gate.
    /// </summary>
    [Fact]
    public void Corpus_WritesAccuracyReport()
    {
        var scored = ScoreCorpus();
        var reportPath = Path.Combine(AppContext.BaseDirectory, ReportFileName);

        File.WriteAllText(reportPath, BuildReport(scored));
        TestContext.Current.TestOutputHelper?.WriteLine($"Detection accuracy report: {reportPath}");

        scored.Count.ShouldBeGreaterThan(100);
    }

    /// <summary>
    /// No corpus column that should be masked may pass through raw, except the known leaks listed here, each waiting
    /// on a planned fix. A new leak fails the build; a fixed one must be removed from the list.
    /// </summary>
    [Fact]
    public void Corpus_HasNoUnexpectedLeaks()
    {
        // Header|reason. Names repeated under a code header look exactly like codes until a name list exists (phase 3).
        string[] knownLeaks = ["Type"];

        var leaks = ScoreCorpus().Where(s => s.IsLeak).Select(s => s.Column.Header).ToList();

        leaks.ShouldBe(knownLeaks, ignoreOrder: true);
    }

    private static List<ScoredColumn> ScoreCorpus()
    {
        var classifier = ColumnClassifier.CreateDefault();
        return LoadCorpus()
            .Select(column => new ScoredColumn(column, classifier.Classify(0, column.Header, [.. column.Samples]).Category))
            .ToList();
    }

    /// <summary>Reads <c>Expected | Header | value; value</c> lines; blank lines and <c>#</c> comments are skipped.</summary>
    private static List<LabeledColumn> LoadCorpus()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Detection", "Accuracy", CorpusFileName);
        var columns = new List<LabeledColumn>();

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var fields = line.Split('|', StringSplitOptions.TrimEntries);
            if (fields.Length != 3)
            {
                throw new InvalidDataException($"Corpus line needs 3 fields separated by '|': {line}");
            }

            var expected = Enum.Parse<SensitiveDataType>(fields[0]);
            var samples = fields[2].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            columns.Add(new LabeledColumn(expected, fields[1], samples));
        }

        return columns;
    }

    private static string BuildReport(IReadOnlyList<ScoredColumn> scored)
    {
        var report = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;

        report.AppendLine("# Detection accuracy");
        report.AppendLine();
        report.AppendLine(culture, $"Columns: {scored.Count}");
        report.AppendLine(culture, $"- Exact type: {Percent(scored.Count(s => s.IsExact), scored.Count)}");
        report.AppendLine(culture, $"- Right group (address parts count as Address): {Percent(scored.Count(s => s.IsRightGroup), scored.Count)}");
        report.AppendLine(culture, $"- Masked or passed correctly (the safety question): {Percent(scored.Count(s => !s.IsLeak && !s.IsOverMasked), scored.Count)}");
        report.AppendLine(culture, $"- Leaks (should be masked, passed raw): {scored.Count(s => s.IsLeak)}");
        report.AppendLine(culture, $"- Over-masked (could pass, got masked): {scored.Count(s => s.IsOverMasked)}");
        report.AppendLine();

        // Precision: of the columns labeled X by Masque, how many really were X.
        // Recall: of the columns that really were X, how many Masque labeled X.
        report.AppendLine("| Type | Columns | Precision | Recall |");
        report.AppendLine("|---|---|---|---|");
        foreach (var type in Enum.GetValues<SensitiveDataType>())
        {
            var actual = scored.Count(s => s.Column.Expected == type);
            var predicted = scored.Count(s => s.Predicted == type);
            if (actual == 0 && predicted == 0)
            {
                continue;
            }

            var correct = scored.Count(s => s.Column.Expected == type && s.IsExact);
            report.AppendLine(culture, $"| {type} | {actual} | {Percent(correct, predicted)} | {Percent(correct, actual)} |");
        }

        report.AppendLine();
        report.AppendLine("## Misses");
        report.AppendLine();
        report.AppendLine("| Header | Expected | Got | Kind |");
        report.AppendLine("|---|---|---|---|");
        foreach (var miss in scored.Where(s => !s.IsExact).OrderBy(s => s.Column.Expected).ThenBy(s => s.Column.Header, StringComparer.Ordinal))
        {
            var kind = miss.IsLeak ? "**LEAK**" : miss.IsOverMasked ? "over-masked" : miss.IsRightGroup ? "same group" : "wrong type, still masked";
            report.AppendLine(culture, $"| {miss.Column.Header} | {miss.Column.Expected} | {miss.Predicted} | {kind} |");
        }

        return report.ToString();
    }

    private static string Percent(int part, int whole) =>
        whole == 0 ? "n/a" : string.Create(CultureInfo.InvariantCulture, $"{(double)part / whole:P0} ({part}/{whole})");
}
