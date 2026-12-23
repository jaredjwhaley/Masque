using System.Text;
using Masque.Core.Tables;

namespace Masque.Csv.Tests;

/// <summary>Pins down adding a column with one value to a CSV file.</summary>
public sealed class CsvAddColumnTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "masque-tests", $"{Guid.NewGuid():N}")).FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string text, bool byteOrderMark = false)
    {
        var path = Path.Combine(_folder, "people.csv");
        File.WriteAllText(path, text, new UTF8Encoding(byteOrderMark));
        return path;
    }

    private static TableChanges Add(object? value) => TableChanges.None with { AddedColumn = new AddedColumn("PayDate", value) };

    /// <summary>The value goes at the end of every row; other text, the delimiter, line endings and byte order mark stay.</summary>
    [Theory]
    [InlineData("2026-12-25", "2026-12-25")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData(40L, "40")]
    [InlineData(-1.5, "-1.5")]
    [InlineData(null, "")]
    public void Save_AddedColumn_FillsEveryRowAndKeepsTheRest(object? value, string written)
    {
        const string original = "Id;Zip;Pay\r\n1;02134;1.50\r\n2;60601;980\r\n";
        var path = Write(original, byteOrderMark: true);

        var backup = CsvFile.Open(path).Save([Add(value)]);

        File.ReadAllText(path).ShouldBe($"Id;Zip;Pay;PayDate\r\n1;02134;1.50;{written}\r\n2;60601;980;{written}\r\n");
        File.ReadAllBytes(path).Take(3).ShouldBe(Encoding.UTF8.Preamble.ToArray());
        File.ReadAllText(backup).ShouldBe(original);
    }

    /// <summary>A short row is filled out first, so the value lands under its header; a row with no values stays blank.</summary>
    [Fact]
    public void SaveCopy_ShortAndBlankRows_LineUp()
    {
        var path = Write("Id,Zip,Pay\n1\n2,60601,980\n,,\n , ,\n");

        var copy = CsvFile.Open(path).SaveCopy([Add("x")], "copy.csv");

        // Every save writes a cell holding only spaces in quotes; its value is the same.
        File.ReadAllText(copy).ShouldBe("Id,Zip,Pay,PayDate\n1,,,x\n2,60601,980,x\n,,,\n\" \",\" \",,\n");
        File.ReadAllText(path).ShouldStartWith("Id,Zip,Pay\n");
    }

    /// <summary>A row with more cells than the header is refused: the new value would land under no header or shift data.</summary>
    [Fact]
    public void Save_RowWiderThanHeader_IsRefused()
    {
        var path = Write("Id,Zip\n1,02134,stray\n");

        Should.Throw<TableFileException>(() => CsvFile.Open(path).Save([Add("x")])).Message.ShouldNotContain("stray");

        Directory.GetFiles(_folder).ShouldHaveSingleItem();
        File.ReadAllText(path).ShouldBe("Id,Zip\n1,02134,stray\n");
    }
}
