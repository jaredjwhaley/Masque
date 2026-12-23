using System.Globalization;
using Masque.Core.Detection;
using Masque.Core.Tables;

namespace Masque.Core.Query;

/// <summary>
/// The one ALTER TABLE statement Masque runs: <c>ALTER TABLE t ADD COLUMN PayDate DEFAULT '2026-12-25'</c>, which adds
/// a column holding one value in every row of a CSV or Excel table. It is kept apart from <see cref="SqlStatement"/>
/// because no database ever runs it: the column is written straight into the file.
/// </summary>
/// <param name="Table">The table's name.</param>
/// <param name="Column">The new column's header and value.</param>
public sealed record AddColumnStatement(string Table, AddedColumn Column)
{
    /// <summary>The form to show in messages.</summary>
    public const string Syntax = "ALTER TABLE <table> ADD COLUMN <header> DEFAULT <value>";

    /// <summary>Whether a statement is an ALTER, so <see cref="Parse"/> should read it.</summary>
    /// <param name="sql">The statement; null or empty is not.</param>
    /// <returns><see langword="true"/> when its first word is ALTER.</returns>
    /// <exception cref="QueryRejectedException">The text has an unterminated string, name or comment.</exception>
    public static bool IsAlter(string? sql) =>
        !string.IsNullOrWhiteSpace(sql) && SqlLexer.Tokenize(sql) is [var first, ..] && first.IsWord("ALTER");

    /// <summary>Reads the statement.</summary>
    /// <param name="sql">The statement's text.</param>
    /// <returns>The table, header and value.</returns>
    /// <exception cref="QueryRejectedException">It isn't exactly the supported form. The message never quotes the value.</exception>
    public static AddColumnStatement Parse(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        var tokens = SqlLexer.Tokenize(sql);
        while (tokens.Count > 0 && tokens[^1].IsSymbol(";"))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        // The words up to DEFAULT are fixed (COLUMN is optional, as in SQL); whatever follows must be one literal.
        // A list pattern matches the tokens by position, and ".. var value" takes the rest.
        if (tokens is [var alter, var table, var tableName, var add, .. var rest]
            && alter.IsWord("ALTER") && table.IsWord("TABLE") && IsName(tableName) && add.IsWord("ADD"))
        {
            if (rest is [var column, _, _, ..] && column.IsWord("COLUMN") && !rest[1].IsWord("DEFAULT"))
            {
                rest = rest[1..];
            }

            if (rest is [var header, var defaultWord, .. var value]
                && IsName(header) && defaultWord.IsWord("DEFAULT") && TryReadLiteral(sql, value, out var literal))
            {
                return new AddColumnStatement(tableName.Text, new AddedColumn(CheckedHeader(header.Text), literal));
            }
        }

        throw new QueryRejectedException(
            $"The only ALTER statement Masque runs is {Syntax}, where the value is one quoted text, a number or NULL: " +
            "no expressions, other columns, column types or constraints.");
    }

    private static bool IsName(SqlToken token) => token.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedName;

    /// <summary>The header without surrounding spaces, refused when it couldn't name a column.</summary>
    private static string CheckedHeader(string header)
    {
        var trimmed = header.Trim();
        if (trimmed.Any(char.IsControl))
        {
            throw new QueryRejectedException("The new column's header may not hold line breaks or control characters.");
        }

        // Configs match headers by letters and digits only, so a header without any couldn't be told from another.
        return HeaderText.Normalize(trimmed).Length > 0
            ? trimmed
            : throw new QueryRejectedException("The new column needs a header with at least one letter or digit.");
    }

    /// <summary>Reads a quoted text, a number (with an optional minus) or NULL; anything else isn't one literal.</summary>
    private static bool TryReadLiteral(string sql, IReadOnlyList<SqlToken> tokens, out object? value)
    {
        value = null;
        switch (tokens)
        {
            case [var token] when token.IsWord("NULL"):
                return true;

            // X'..' is a byte string, which a cell can't hold.
            case [{ Kind: SqlTokenKind.String } token] when sql[token.Start] is not ('X' or 'x'):
                value = token.Text;
                return true;

            case [{ Kind: SqlTokenKind.Number } token]:
                value = ReadNumber(token.Text);
                return value is not null;

            case [var sign, { Kind: SqlTokenKind.Number } token] when sign.IsSymbol("-"):
                value = ReadNumber("-" + token.Text);
                return value is not null;

            default:
                return false;
        }
    }

    /// <summary>A number as a whole number when it is one, else a double; null when a cell can't hold it.</summary>
    private static object? ReadNumber(string text)
    {
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
        {
            return whole;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : null;
    }
}
