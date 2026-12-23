using Masque.Core.Tables;
using Masque.Csv;
using Shouldly;
using Xunit;

namespace Masque.Csv.Tests;

/// <summary>CSV files read and saved without a header row (made-up values).</summary>
public sealed class CsvNoHeaderTests : IDisposable
{
    private static readonly HashSet<int> FirstTable = [0];

    private readonly string _folder = Directory.CreateTempSubdirectory("masque-tests-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ITableFile Open(string content)
    {
        var path = Path.Combine(_folder, "roster.csv");
        File.WriteAllText(path, content);
        return CsvFile.Open(path).WithoutHeaderRow(FirstTable);
    }

    /// <summary>The first row joins the data, and the widest row decides how many columns there are.</summary>
    [Fact]
    public void WithoutHeaderRow_FirstRowIsData_WidestRowSetsTheColumns()
    {
        var table = Open("Maria,Lopez\nBo,Yen,40\n").Tables[0];

        table.HasHeaderRow.ShouldBeFalse();
        table.Headers.ShouldBe(["Column1", "Column2", "Column3"]);
        table.Rows.Count.ShouldBe(2);
        table.Rows[0].ShouldBe(["Maria", "Lopez"]);
    }

    /// <summary>Changes, deletes and new rows are saved with no header row, keeping line endings and delimiter.</summary>
    [Fact]
    public void Save_WritesNoHeaderRow()
    {
        var file = Open("Maria;38\r\nBo;40\r\nCy;12\r\n");

        file.Save([new TableChanges([new CellChange(0, 1, 39L)], [1], [["Di", 8L]])]);

        File.ReadAllText(file.Path).ShouldBe("Maria;39\r\nCy;12\r\nDi;8\r\n");
    }

    /// <summary>There is nowhere to write a new column's name, so the file is left alone.</summary>
    [Fact]
    public void Save_AddedColumn_IsRefused()
    {
        var file = Open("Maria,38\n");

        Should.Throw<TableFileException>(() => file.Save([TableChanges.None with { AddedColumn = new AddedColumn("PayDate", null) }]))
            .Message.ShouldContain("no header row");

        File.ReadAllText(file.Path).ShouldBe("Maria,38\n");
    }
}
