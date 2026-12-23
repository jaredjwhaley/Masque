using System.Globalization;
using Masque.Core.Detection;
using Masque.Core.Fakes;
using Masque.Core.Policy;

namespace Masque.Core.Tables;

/// <summary>What a fake copy holds, in counts only: safe to show an AI assistant.</summary>
/// <param name="CopyPath">The copy's full path.</param>
/// <param name="RowCount">Data rows copied, across all tables.</param>
/// <param name="FakedCellCounts">Cells replaced by a fake, per type. Kept types don't appear.</param>
/// <param name="StrayValuesFaked">Values in kept columns that looked sensitive and were faked as free text.</param>
public sealed record FakeCopyResult(
    string CopyPath,
    int RowCount,
    IReadOnlyDictionary<SensitiveDataType, int> FakedCellCounts,
    int StrayValuesFaked);

/// <summary>
/// Writes a fake copy of a CSV or Excel file: every value the privacy standards require masked becomes a realistic
/// fake (<see cref="FakeMaker"/>), and every other value is left exactly as it is, so a test system gets the real
/// amounts, codes and pay dates with made-up people. The copy goes through the file's own save-as
/// (<see cref="ITableFile.SaveCopy"/>): beside the source, same file type, never overwriting, the source untouched.
/// </summary>
/// <remarks>
/// This path never passes through Masque's query gate, whose write path turns tokens back into real values; and every
/// fake is checked against the token vault, so the copy holds no value Masque would read as a token. Raw grants in an
/// access policy don't apply: they are one person's view, and a copy is for other people and systems. Runs one cell
/// at a time: the fakes vault and <see cref="FakeMaker"/> are single-threaded, and vault lookups are most of the work.
/// </remarks>
/// <param name="maker">Makes and remembers the fakes.</param>
/// <param name="classifier">Spots stray sensitive values in kept columns.</param>
public sealed class FakeCopyWriter(FakeMaker maker, ColumnClassifier classifier)
{
    private readonly FakeMaker _maker = maker ?? throw new ArgumentNullException(nameof(maker));
    private readonly ColumnClassifier _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));

    /// <summary>"payroll.csv" gives "payroll.fake.csv", in the same folder.</summary>
    /// <param name="sourcePath">The data file.</param>
    /// <returns>The default path for its fake copy.</returns>
    public static string DefaultCopyPath(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var folder = Path.GetDirectoryName(sourcePath) ?? string.Empty;
        var name = $"{Path.GetFileNameWithoutExtension(sourcePath)}{MasqueFileNames.FakeMarker}{Path.GetExtension(sourcePath)}";
        return Path.Combine(folder, name);
    }

    /// <summary>Writes the fake copy.</summary>
    /// <param name="file">The source file, as read.</param>
    /// <param name="columnTypes">Each table's reviewed column types, in table and column order.</param>
    /// <param name="requirements">What the privacy standards require masked; everything else is kept.</param>
    /// <param name="copyPath">The copy's file name, or a path in the source's folder.</param>
    /// <returns>The copy's path and counts.</returns>
    /// <exception cref="ArgumentException">The types don't cover every table.</exception>
    /// <exception cref="TableFileException">The copy can't be written (see <see cref="ITableFile.SaveCopy"/>).</exception>
    public FakeCopyResult Write(
        ITableFile file,
        IReadOnlyList<IReadOnlyList<SensitiveDataType>> columnTypes,
        MaskingRequirements requirements,
        string copyPath)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(columnTypes);
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentException.ThrowIfNullOrWhiteSpace(copyPath);

        if (columnTypes.Count != file.Tables.Count)
        {
            throw new ArgumentException("Every table in the file needs its column types.", nameof(columnTypes));
        }

        var fakedCellCounts = new Dictionary<SensitiveDataType, int>();
        var strayValuesFaked = 0;
        var rowCount = 0;
        var changesPerTable = new List<TableChanges>(file.Tables.Count);

        // Closed (saved) before the copy is written: a copy must never hold a fake the vault could forget.
        using (_maker.BeginBatch())
        {
            for (var tableIndex = 0; tableIndex < file.Tables.Count; tableIndex++)
            {
                var table = file.Tables[tableIndex];
                var types = columnTypes[tableIndex];
                var updates = new List<CellChange>();

                for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
                {
                    var row = table.Rows[rowIndex];
                    for (var columnIndex = 0; columnIndex < row.Count; columnIndex++)
                    {
                        var realValue = row[columnIndex];
                        if (string.IsNullOrWhiteSpace(realValue))
                        {
                            continue;
                        }

                        // A column the config doesn't list is unknown, so it is faked as free text (fail closed).
                        var columnType = columnIndex < types.Count ? types[columnIndex] : SensitiveDataType.FreeText;
                        var typeToFake = TypeToFake(columnType, realValue, requirements, out var isStray);
                        if (typeToFake is not { } fakeType)
                        {
                            continue;
                        }

                        var fake = _maker.MakeFake(fakeType, realValue);
                        if (string.Equals(fake, realValue, StringComparison.Ordinal))
                        {
                            // Only a grouped type keeps its value (an age under 90); nothing is written for it.
                            continue;
                        }

                        updates.Add(new CellChange(rowIndex, columnIndex, TypedLike(realValue, fake)));
                        fakedCellCounts[fakeType] = fakedCellCounts.GetValueOrDefault(fakeType) + 1;
                        strayValuesFaked += isStray ? 1 : 0;
                    }
                }

                rowCount += table.Rows.Count;
                changesPerTable.Add(new TableChanges(updates, [], []));
            }
        }

        var savedPath = file.SaveCopy(changesPerTable, copyPath);
        return new FakeCopyResult(savedPath, rowCount, fakedCellCounts, strayValuesFaked);
    }

    /// <summary>
    /// The type a value is faked as: its column's type when the standards mask it, free text when a kept value looks
    /// sensitive anyway, or <see langword="null"/> to keep it.
    /// </summary>
    private SensitiveDataType? TypeToFake(SensitiveDataType columnType, string realValue, MaskingRequirements requirements, out bool isStray)
    {
        isStray = false;
        if (requirements.Masks(columnType))
        {
            return columnType;
        }

        if (_classifier.KeptValueNeedsMasking(columnType, realValue, requirements))
        {
            isStray = true;
            return SensitiveDataType.FreeText;
        }

        return null;
    }

    /// <summary>
    /// A whole number stays a number (an SSN a spreadsheet stores as a number keeps its cell type); anything else is
    /// written as text. A fake with a leading zero stays text, since a number would drop the zero.
    /// </summary>
    private static object TypedLike(string realValue, string fake) =>
        IsPlainWholeNumber(realValue) && IsPlainWholeNumber(fake)
            ? long.Parse(fake, NumberStyles.None, CultureInfo.InvariantCulture)
            : fake;

    /// <summary>Digits only, no leading zero, and short enough for a <see cref="long"/>.</summary>
    private static bool IsPlainWholeNumber(string text) =>
        text.Length is > 0 and <= 18 && text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0');
}
