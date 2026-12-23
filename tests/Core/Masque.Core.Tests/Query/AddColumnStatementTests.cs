using Masque.Core.Query;

namespace Masque.Core.Tests.Query;

/// <summary>
/// Pins down the one ALTER TABLE form Masque runs: a new column with a header and one literal (or NULL) for every row.
/// </summary>
public class AddColumnStatementTests
{
    /// <summary>Each literal kind is read as the value to store; quoted digits stay text, so leading zeros survive.</summary>
    [Theory]
    [InlineData("ALTER TABLE Sheet1 ADD COLUMN PayDate DEFAULT '2026-12-25'", "Sheet1", "PayDate", "2026-12-25")]
    [InlineData("alter table [Sheet 1] add [Pay Date] default N'It''s';", "Sheet 1", "Pay Date", "It's")]
    [InlineData("ALTER TABLE t ADD COLUMN \"  Code \" DEFAULT '007'", "t", "Code", "007")]
    [InlineData("ALTER TABLE t ADD COLUMN Hours DEFAULT 40", "t", "Hours", 40L)]
    [InlineData("ALTER TABLE t ADD COLUMN Offset DEFAULT -1.5", "t", "Offset", -1.5)]
    [InlineData("ALTER TABLE t ADD COLUMN Note DEFAULT NULL", "t", "Note", null)]
    public void Parse_Literal_IsRead(string sql, string table, string header, object? value)
    {
        AddColumnStatement.IsAlter(sql).ShouldBeTrue();

        var statement = AddColumnStatement.Parse(sql);

        statement.Table.ShouldBe(table);
        statement.Column.Header.ShouldBe(header);
        statement.Column.Value.ShouldBe(value);
    }

    /// <summary>
    /// Anything else is refused: no default, expressions, functions, other columns, parameters, byte strings, types and
    /// constraints, a second statement, other ALTERs, and headers with no letter or digit. The message never quotes the value.
    /// </summary>
    [Theory]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT 'secret' || 'x'")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT ('secret')")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT date('now')")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT Ssn")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT \"Ssn\"")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT @value")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT X'00'")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT 1x2")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT 1e999")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate TEXT DEFAULT 'secret'")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT 'secret' NOT NULL")]
    [InlineData("ALTER TABLE t ADD COLUMN PayDate DEFAULT 'secret'; DROP TABLE t")]
    [InlineData("ALTER TABLE main.t ADD COLUMN PayDate DEFAULT 'secret'")]
    [InlineData("ALTER TABLE t DROP COLUMN PayDate")]
    [InlineData("ALTER TABLE t RENAME TO u")]
    [InlineData("ALTER TABLE t ADD COLUMN \"\" DEFAULT 'secret'")]
    [InlineData("ALTER TABLE t ADD COLUMN \"  \" DEFAULT 'secret'")]
    [InlineData("ALTER TABLE t ADD COLUMN \"--\" DEFAULT 'secret'")]
    [InlineData("ALTER TABLE t ADD COLUMN \"Pay\nDate\" DEFAULT 'secret'")]
    public void Parse_AnythingElse_IsRefusedWithoutTheValue(string sql) =>
        Should.Throw<QueryRejectedException>(() => AddColumnStatement.Parse(sql)).Message.ShouldNotContain("secret");

    /// <summary>Other statements aren't taken for an ALTER, even when they mention one.</summary>
    [Theory]
    [InlineData("SELECT 'ALTER TABLE' FROM t")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("")]
    [InlineData(null)]
    public void IsAlter_OtherStatements_AreNot(string? sql) => AddColumnStatement.IsAlter(sql).ShouldBeFalse();
}
