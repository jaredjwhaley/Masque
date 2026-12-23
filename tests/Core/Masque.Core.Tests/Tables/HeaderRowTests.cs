using Masque.Core.Tables;
using Shouldly;
using Xunit;

namespace Masque.Core.Tests.Tables;

/// <summary>Whether a first row may be data. All values are made up.</summary>
public sealed class HeaderRowTests
{
    /// <summary>One cell that reads like a value is enough, whatever the other cells say.</summary>
    [Theory]
    [InlineData("Maria")]
    [InlineData("Lopez")]
    [InlineData("Lopez, Maria")]
    [InlineData("Garcia Lopez")]
    [InlineData("Springfield")]
    [InlineData("Salt Lake City")]
    [InlineData("TX")]
    [InlineData("Canada")]
    [InlineData("12 Oak Street")]
    [InlineData("A1001")]
    [InlineData("38.5")]
    [InlineData("$1,500.00")]
    [InlineData("(12.50)")]
    [InlineData("2026-12-18")]
    [InlineData("900-12-3456")]
    [InlineData("maria@example.com")]
    public void MayBeData_CellReadsLikeAValue_IsTrue(string cell) =>
        HeaderRow.MayBeData(["Pay Date", cell, "Status"], [[], [], []]).ShouldBeTrue();

    /// <summary>Common column names, including ones that are also names or places, raise no question.</summary>
    [Theory]
    [InlineData("ID")]
    [InlineData("State")]
    [InlineData("Address1")]
    [InlineData("Address 2")]
    [InlineData("401k")]
    [InlineData("401(k) Match")]
    [InlineData("Q1")]
    [InlineData("Dept Code")]
    [InlineData("Employer Match %")]
    [InlineData("")]
    public void MayBeData_OrdinaryHeader_IsFalse(string cell) =>
        HeaderRow.MayBeData(["Pay Date", cell, "Status"], [["2026-12-18"], ["x"], ["A"]]).ShouldBeFalse();

    /// <summary>A cell that appears again below it (ignoring case and spaces) is a value; column names don't repeat.</summary>
    [Fact]
    public void MayBeData_CellRepeatsBelow_IsTrue()
    {
        HeaderRow.MayBeData(["Pay Date", "Night"], [["2026-12-18"], ["Day", " NIGHT "]]).ShouldBeTrue();
        HeaderRow.MayBeData(["Pay Date", "Night"], [["Night"], ["Day"]]).ShouldBeFalse();
    }

    /// <summary>A row with no name Masque knows raises the question, even when no cell stands out.</summary>
    [Fact]
    public void MayBeData_NothingRecognized_IsTrue() => HeaderRow.MayBeData(["Zorbex", "Quill"], [[], []]).ShouldBeTrue();

    /// <summary>
    /// Every header in the detection corpus, beside one known header, raises no question: they are what real files look
    /// like, and asking about them would teach people to answer without looking. The one exception is "ST" for state,
    /// which is also a surname; that costs a question rather than risking a name.
    /// </summary>
    [Fact]
    public void MayBeData_CorpusHeaders_AreNotQuestioned()
    {
        var corpus = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Detection", "Accuracy", "DetectionCorpus.txt"));
        var headers = corpus.Where(line => line.Contains('|', StringComparison.Ordinal) && !line.StartsWith('#')).Select(line => line.Split('|')[1].Trim()).ToList();

        headers.Count.ShouldBeGreaterThan(100);
        headers.Where(header => HeaderRow.MayBeData(["Pay Date", header], [[], []])).ShouldBe(["ST"]);
    }
}
