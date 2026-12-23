using Masque.Core.Config;
using Masque.Core.Detection;

namespace Masque.Core.Tests.Config;

/// <summary>
/// Pins down what happens to a reviewed config when a column is added: the reviewed categories are proposed again, the
/// new column is pointed out, and nothing is ever marked reviewed or overwritten.
/// </summary>
public sealed class ConfigCarryOverTests : IDisposable
{
    private static readonly string[] Headers = ["PersonId", "Name", "Extra"];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "masque-tests", $"{Guid.NewGuid():N}");
    private readonly ConfigStore _store;
    private readonly ConfigProposer _proposer;

    // "Extra" isn't in the reviewed config, as after a hand edit; the others hold choices the detectors wouldn't make.
    private readonly MaskConfig _reviewed = new(SchemaFingerprint.Compute(Headers), ReviewedByPerson: true,
        [new ColumnRule("PersonId", SensitiveDataType.Safe, "checked"), new ColumnRule("Name", SensitiveDataType.Code, "checked")]);

    public ConfigCarryOverTests()
    {
        _store = new ConfigStore(_folder);
        _proposer = new ConfigProposer(_store, ColumnClassifier.CreateDefault());
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private TableConfig CarryOver() => _proposer.CarryOver("people", _reviewed, Headers, "PayDate", "2026-12-25");

    /// <summary>Reviewed categories carry over, the new column gets a flagged proposal, and a person must still review.</summary>
    [Fact]
    public void CarryOver_KeepsReviewedCategories_AndIsNotReviewed()
    {
        var saved = CarryOver();

        saved.Config.ReviewedByPerson.ShouldBeFalse();
        saved.Config.Fingerprint.ShouldBe(SchemaFingerprint.Compute([.. Headers, "PayDate"]));
        saved.Config.Columns.Select(column => (column.Header, column.Category)).ShouldBe(
        [
            ("PersonId", SensitiveDataType.Safe), ("Name", SensitiveDataType.Code),
            ("Extra", SensitiveDataType.FreeText), ("PayDate", SensitiveDataType.NonPersonalDate),
        ]);
        saved.Config.Columns[0].Reason.ShouldContain("carried over");
        saved.Config.Columns[2].Reason.ShouldContain("please check");
        saved.Config.Columns[3].Reason.ShouldStartWith("NEW, please check");
        _store.Load(saved.Config.Fingerprint)!.ReviewedByPerson.ShouldBeFalse();
    }

    /// <summary>The config never holds the value written.</summary>
    [Fact]
    public void CarryOver_File_HoldsNoValue() => File.ReadAllText(CarryOver().ConfigPath).ShouldNotContain("2026-12-25");

    /// <summary>A config already on disk for the new headers, reviewed or not, is used as it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CarryOver_ConfigExists_IsLeftUntouched(bool reviewedByPerson)
    {
        var existing = new MaskConfig(SchemaFingerprint.Compute([.. Headers, "PayDate"]), reviewedByPerson, [new ColumnRule("PayDate", SensitiveDataType.Date, "mine")]);
        _store.Save(existing);
        var before = File.ReadAllText(_store.PathFor(existing.Fingerprint));

        CarryOver().Config.ReviewedByPerson.ShouldBe(reviewedByPerson);

        File.ReadAllText(_store.PathFor(existing.Fingerprint)).ShouldBe(before);
    }

    /// <summary>An unreviewed config's guesses can't be passed off as reviewed.</summary>
    [Fact]
    public void CarryOver_FromUnreviewedConfig_Throws() => Should.Throw<ArgumentException>(() =>
        _proposer.CarryOver("people", _reviewed with { ReviewedByPerson = false }, Headers, "PayDate", null));
}
