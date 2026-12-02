namespace Masque.Core.Query;

/// <summary>
/// Walks a statement's tokens once, left to right, keeping a stack of scopes (one per open parenthesis) so each token
/// is judged in context: which clause it is in, and whether it is inside a subquery, a function call or a plain
/// group. Enforces the statement-shape rules here and the masked-column rules in <c>SqlWalker.Masked.cs</c>.
/// </summary>
internal sealed partial class SqlWalker
{
    private readonly List<SqlToken> _tokens;
    private readonly IReadOnlyDictionary<string, SensitiveDataType> _maskedColumns;
    private readonly int[] _matchingParenthesis;
    private readonly Stack<Scope> _scopes = new();
    private readonly List<TableReference> _tables = [];
    private readonly HashSet<string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cteNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _cteOpens = [];
    private readonly List<TokenFilter> _filters = [];

    /// <summary>Values the statement writes, by token index; a typed entry (masked target) is added before any untyped one.</summary>
    private readonly Dictionary<int, WrittenValue> _written = [];

    /// <summary>An INSERT's column list, each with its masked type (null when unmasked); null when there is no list.</summary>
    private List<(string Name, SensitiveDataType? Type)>? _insertColumns;
    private TableReference? _writeTarget;
    private int _mainIndex;
    private StatementKind _kind;

    /// <summary>Prepares a walk.</summary>
    /// <param name="tokens">The statement's tokens, trailing semicolons removed.</param>
    /// <param name="maskedColumns">Masked column names and aliases, with their types; empty to check shape only.</param>
    public SqlWalker(List<SqlToken> tokens, IReadOnlyDictionary<string, SensitiveDataType> maskedColumns)
    {
        _tokens = tokens;
        _maskedColumns = maskedColumns;
        _matchingParenthesis = MatchParentheses(tokens);
    }

    /// <summary>Where a token sits.</summary>
    private enum ScopeKind
    {
        Root, Cte, Derived, Exists, InSubquery, Scalar, Group, Function, InList, ValuesRow, Window,
    }

    /// <summary>Which clause of its query a token is in.</summary>
    private enum Clause
    {
        None, Select, From, On, Where, GroupBy, Having, OrderBy, Limit, Set, InsertSource, Values,
    }

    /// <summary>Checks the statement.</summary>
    /// <returns>Its kind, tables and token-filter candidates.</returns>
    /// <exception cref="QueryRejectedException">A rule is broken.</exception>
    public WalkResult Walk()
    {
        CheckWords();
        ReadHeader();

        _scopes.Push(new Scope(ScopeKind.Root, -1, inWriteSource: false, functionName: null, parent: null));

        var tokenIndex = 0;
        while (tokenIndex < _tokens.Count)
        {
            tokenIndex = Step(tokenIndex);
        }

        if (_writeTarget is not null && !(_writeTarget.Schema is null && _aliases.Contains(_writeTarget.Name)))
        {
            _tables.Insert(0, _writeTarget);
        }

        var tables = _tables.DistinctBy(t => t.Qualified, StringComparer.OrdinalIgnoreCase).ToList();

        // A literal compared with a masked column (in a written CASE, say) is a filter, not a stored value.
        var filterStarts = _filters.Select(f => f.Start).ToHashSet();
        var written = _written.Values.Where(v => !filterStarts.Contains(v.Start)).OrderBy(v => v.Start).ToList();
        return new WalkResult(_kind, tables, _filters, written);
    }

    /// <summary>
    /// Adds aliases of masked columns (<c>SSN AS k</c> or <c>SSN k</c>) to the masked names, repeating until nothing
    /// new is found, so a renamed column stays masked through subqueries and WITH.
    /// </summary>
    /// <param name="tokens">The statement's tokens.</param>
    /// <param name="maskedColumns">The masked column names.</param>
    /// <returns>The masked names plus their aliases (case-insensitive).</returns>
    public static Dictionary<string, SensitiveDataType> TrackAliases(List<SqlToken> tokens, IReadOnlyDictionary<string, SensitiveDataType> maskedColumns)
    {
        var names = new Dictionary<string, SensitiveDataType>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, type) in maskedColumns)
        {
            names.TryAdd(name, type);
        }

        bool aliasAdded;
        do
        {
            aliasAdded = false;
            for (var tokenIndex = 0; tokenIndex < tokens.Count; tokenIndex++)
            {
                if (!SqlKeywords.IsName(tokens[tokenIndex]))
                {
                    continue;
                }

                var end = ChainEnd(tokens, tokenIndex);
                if (names.TryGetValue(tokens[end].Text, out var type))
                {
                    var afterNameIndex = end + 1;
                    var alias = afterNameIndex + 1 < tokens.Count && tokens[afterNameIndex].IsWord("AS") && SqlKeywords.IsName(tokens[afterNameIndex + 1]) ? tokens[afterNameIndex + 1].Text
                        : afterNameIndex < tokens.Count && SqlKeywords.IsName(tokens[afterNameIndex]) ? tokens[afterNameIndex].Text
                        : null;

                    aliasAdded |= alias is not null && names.TryAdd(alias, type);
                }

                tokenIndex = end;
            }
        }
        while (aliasAdded);

        return names;
    }

    // ---- Statement shape ----

    /// <summary>Refuses semicolons between statements and forbidden words.</summary>
    private void CheckWords()
    {
        if (_tokens.Count == 0)
        {
            throw new QueryRejectedException("The query is empty. Send one SELECT, INSERT, UPDATE or DELETE statement.");
        }

        if (_tokens.Any(t => t.IsSymbol(";")))
        {
            throw new QueryRejectedException("Send one statement at a time; the query contains more than one.");
        }

        foreach (var token in _tokens.Where(t => t.Kind == SqlTokenKind.Word))
        {
            if (SqlKeywords.SetOperators.Contains(token.Text))
            {
                throw new QueryRejectedException(
                    "UNION, INTERSECT and EXCEPT are not allowed: Masque traces each result column to one source column, " +
                    "and set operators hide where rows came from. Run each part as its own query.");
            }

            if (SqlKeywords.Forbidden.Contains(token.Text))
            {
                throw new QueryRejectedException(
                    $"The query uses {token.Text.ToUpperInvariant()}, which Masque doesn't allow (it changes schema or " +
                    "settings, runs code, starts another statement or hides where results come from). If it is a name, quote it.");
            }
        }
    }

    /// <summary>Reads the optional WITH list and finds the main statement's keyword.</summary>
    private void ReadHeader()
    {
        var tokenIndex = 0;

        if (_tokens[0].IsWord("WITH"))
        {
            tokenIndex = 1;
            if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsWord("RECURSIVE"))
            {
                tokenIndex++;
            }

            while (true)
            {
                if (tokenIndex >= _tokens.Count || !SqlKeywords.IsName(_tokens[tokenIndex]))
                {
                    throw new QueryRejectedException("Each WITH entry needs a name.");
                }

                _cteNames.Add(_tokens[tokenIndex].Text);
                tokenIndex++;

                if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsSymbol("("))
                {
                    throw new QueryRejectedException(
                        "Column lists after a WITH name aren't supported; name the columns inside the query with AS instead.");
                }

                if (tokenIndex >= _tokens.Count || !_tokens[tokenIndex].IsWord("AS"))
                {
                    throw new QueryRejectedException("Each WITH entry needs AS (SELECT ...).");
                }

                tokenIndex++;
                if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsWord("NOT"))
                {
                    tokenIndex++;
                }

                if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsWord("MATERIALIZED"))
                {
                    tokenIndex++;
                }

                if (tokenIndex + 1 >= _tokens.Count || !_tokens[tokenIndex].IsSymbol("(") || !_tokens[tokenIndex + 1].IsWord("SELECT"))
                {
                    throw new QueryRejectedException("Each WITH entry must hold one SELECT in parentheses.");
                }

                _cteOpens.Add(tokenIndex);
                tokenIndex = _matchingParenthesis[tokenIndex] + 1;

                if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsSymbol(","))
                {
                    tokenIndex++;
                    continue;
                }

                break;
            }
        }

        _mainIndex = tokenIndex;
        _kind = tokenIndex < _tokens.Count && _tokens[tokenIndex].Kind == SqlTokenKind.Word
            ? _tokens[tokenIndex].Text.ToUpperInvariant() switch
            {
                "SELECT" => StatementKind.Select,
                "INSERT" => StatementKind.Insert,
                "UPDATE" => StatementKind.Update,
                "DELETE" => StatementKind.Delete,
                _ => throw NotAStatement(),
            }
            : throw NotAStatement();

        static QueryRejectedException NotAStatement() =>
            new("Masque runs one SELECT, INSERT, UPDATE or DELETE statement (optionally after WITH).");
    }

    /// <summary>Handles the token at <paramref name="tokenIndex"/> and returns the index of the next one to handle.</summary>
    private int Step(int tokenIndex)
    {
        var token = _tokens[tokenIndex];

        if (Current.Kind == ScopeKind.Root && tokenIndex < _mainIndex)
        {
            // The WITH header: its names were read already; only the bodies need walking.
            return _cteOpens.Contains(tokenIndex) ? Push(ScopeKind.Cte, tokenIndex) : tokenIndex + 1;
        }

        if (tokenIndex == _mainIndex)
        {
            return _kind switch
            {
                StatementKind.Insert => StartInsert(tokenIndex),
                StatementKind.Update => StartUpdate(tokenIndex),
                StatementKind.Delete => StartDelete(tokenIndex),
                _ => OnKeyword(tokenIndex),
            };
        }

        return token.Kind switch
        {
            SqlTokenKind.Symbol => OnSymbol(tokenIndex),
            SqlTokenKind.Word when !SqlKeywords.IsName(token) => OnKeyword(tokenIndex),
            SqlTokenKind.Word or SqlTokenKind.QuotedName => OnName(tokenIndex),
            SqlTokenKind.Number => OnNumber(tokenIndex),
            SqlTokenKind.String or SqlTokenKind.Parameter => OnValue(tokenIndex),
            _ => tokenIndex + 1,
        };
    }

    /// <summary>
    /// Records a string literal or named parameter as written, without a type, when it sits where a write takes its
    /// values from: an UPDATE's SET clause, an INSERT's VALUES, or the select list of a query whose rows are written.
    /// A value already recorded with its masked column's type keeps that entry.
    /// </summary>
    private int OnValue(int tokenIndex)
    {
        var query = Current;
        while (!query.IsQuery && query.Parent is not null)
        {
            query = query.Parent;
        }

        var isWritten = (query.Kind == ScopeKind.Root && query.Clause is Clause.Set or Clause.Values)
            || (query.InWriteSource && query.Clause == Clause.Select);

        if (isWritten)
        {
            RecordWritten(tokenIndex, type: null);
        }

        return tokenIndex + 1;
    }

    /// <summary>Records the literal or named parameter at <paramref name="tokenIndex"/> as a written value; positional <c>?</c> is skipped.</summary>
    private void RecordWritten(int tokenIndex, SensitiveDataType? type)
    {
        var token = _tokens[tokenIndex];
        var kind = token.Kind switch
        {
            SqlTokenKind.String => TokenFilterKind.Literal,
            SqlTokenKind.Parameter when !token.Text.StartsWith('?') => TokenFilterKind.Parameter,
            _ => (TokenFilterKind?)null,
        };

        if (kind is not null)
        {
            _written.TryAdd(tokenIndex, new WrittenValue(token.Text, kind.Value, type, token.Start, token.Length));
        }
    }

    private Scope Current => _scopes.Peek();

    private int StartInsert(int tokenIndex)
    {
        var position = tokenIndex + 1;
        if (position < _tokens.Count && _tokens[position].IsWord("OR"))
        {
            throw new QueryRejectedException("INSERT OR ... isn't allowed: it can replace or change existing rows.");
        }

        if (position < _tokens.Count && _tokens[position].IsWord("INTO"))
        {
            position++;
        }

        var end = ReadTableName(position, "INSERT");
        _tables.Add(ToTable(position, end));
        position = end + 1;

        if (position < _tokens.Count && _tokens[position].IsSymbol("("))
        {
            _insertColumns = [];
            for (var columnTokenIndex = position + 1; columnTokenIndex < _matchingParenthesis[position]; columnTokenIndex++)
            {
                var isName = (columnTokenIndex - position) % 2 == 1;
                var expected = isName ? SqlKeywords.IsName(_tokens[columnTokenIndex]) : _tokens[columnTokenIndex].IsSymbol(",");
                if (!expected)
                {
                    throw new QueryRejectedException("An INSERT column list may hold only column names.");
                }

                if (isName)
                {
                    _insertColumns.Add((_tokens[columnTokenIndex].Text, _maskedColumns.TryGetValue(_tokens[columnTokenIndex].Text, out var type) ? type : null));
                }
            }

            position = _matchingParenthesis[position] + 1;
        }

        Current.InWriteSource = true;
        Current.Clause = Clause.InsertSource;

        if (position + 1 < _tokens.Count && _tokens[position].IsWord("DEFAULT") && _tokens[position + 1].IsWord("VALUES"))
        {
            return position + 2;
        }

        if (position >= _tokens.Count || !(_tokens[position].IsWord("VALUES") || _tokens[position].IsWord("SELECT")))
        {
            throw new QueryRejectedException("INSERT needs VALUES (...) or a SELECT after its table and columns.");
        }

        return position;
    }

    private int StartUpdate(int tokenIndex)
    {
        var position = tokenIndex + 1;
        if (position < _tokens.Count && _tokens[position].IsWord("OR"))
        {
            throw new QueryRejectedException("UPDATE OR ... isn't allowed: it can replace rows.");
        }

        position = SkipTop(position);
        var end = ReadTableName(position, "UPDATE");
        _writeTarget = ToTable(position, end);
        position = SkipHint(SkipAlias(end + 1));

        if (position >= _tokens.Count || !_tokens[position].IsWord("SET"))
        {
            throw new QueryRejectedException("UPDATE needs SET after its table.");
        }

        Current.Clause = Clause.Set;
        Current.ItemStart = position + 1;
        return position + 1;
    }

    private int StartDelete(int tokenIndex)
    {
        var position = SkipTop(tokenIndex + 1);
        if (position < _tokens.Count && _tokens[position].IsWord("FROM"))
        {
            return position;
        }

        // SQL Server's DELETE alias FROM table alias ... names the target before FROM.
        var end = ReadTableName(position, "DELETE");
        _writeTarget = ToTable(position, end);
        return end + 1;
    }

    private int OnKeyword(int tokenIndex)
    {
        var scope = Current;
        var word = _tokens[tokenIndex].Text.ToUpperInvariant();

        switch (word)
        {
            case "SELECT":
                RequireQueryScope(scope, word);
                if (scope.HasSelect)
                {
                    throw new QueryRejectedException("Send one statement at a time; the query contains more than one SELECT at the same level.");
                }

                scope.HasSelect = true;
                scope.Clause = Clause.Select;
                scope.ItemStart = SkipSelectModifiers(tokenIndex + 1);
                return scope.ItemStart;

            case "FROM":
            case "JOIN":
            case "APPLY":
                RequireQueryScope(scope, word);
                scope.Clause = Clause.From;
                return ReadTableSource(tokenIndex + 1);

            case "USING":
                RequireQueryScope(scope, word);
                return SkipUsingList(tokenIndex + 1);

            case "ON":
                return SetClause(scope, word, Clause.On, tokenIndex + 1);

            case "WHERE":
                return SetClause(scope, word, Clause.Where, tokenIndex + 1);

            case "HAVING":
                return SetClause(scope, word, Clause.Having, tokenIndex + 1);

            case "GROUP":
                RequireBy(tokenIndex, word);
                return SetClause(scope, word, Clause.GroupBy, tokenIndex + 2);

            case "ORDER":
            case "PARTITION":
                RequireBy(tokenIndex, word);
                if (scope.Kind is not (ScopeKind.Window or ScopeKind.Function))
                {
                    RequireQueryScope(scope, word);
                }

                scope.Clause = Clause.OrderBy;
                return tokenIndex + 2;

            case "WINDOW":
                return SetClause(scope, word, Clause.OrderBy, tokenIndex + 1);

            case "LIMIT":
            case "OFFSET":
            case "FETCH":
                return SetClause(scope, word, Clause.Limit, tokenIndex + 1);

            case "WHEN":
                scope.Effective.InWhen = true;
                return tokenIndex + 1;

            case "THEN":
                scope.Effective.InWhen = false;
                return tokenIndex + 1;

            case "VALUES":
                if (scope.Kind != ScopeKind.Root || scope.Clause != Clause.InsertSource)
                {
                    throw new QueryRejectedException("VALUES is only allowed as the rows of an INSERT.");
                }

                scope.Clause = Clause.Values;
                return tokenIndex + 1;

            case "SET":
                throw new QueryRejectedException("SET is only allowed in an UPDATE's SET clause.");

            case "INTO":
                throw new QueryRejectedException("SELECT INTO isn't allowed: it creates a table. Use INSERT INTO ... SELECT instead.");

            case "WITH":
                throw new QueryRejectedException("WITH is only allowed at the start of the statement (or as a table hint).");

            case "INSERT":
            case "UPDATE":
            case "DELETE":
                throw new QueryRejectedException("Send one statement at a time; the query contains more than one.");

            default:
                return tokenIndex + 1;
        }
    }

    private int OnSymbol(int tokenIndex)
    {
        var scope = Current;

        switch (_tokens[tokenIndex].Text)
        {
            case "(":
                return OpenParenthesis(tokenIndex);

            case ")":
                _scopes.Pop();
                return scope.Kind == ScopeKind.Derived ? SkipAlias(tokenIndex + 1) : tokenIndex + 1;

            case "," when scope.IsQuery && scope.Clause == Clause.From:
                return ReadTableSource(tokenIndex + 1);

            case "," when scope.IsQuery && scope.Clause is Clause.Select or Clause.Set:
                scope.ItemStart = tokenIndex + 1;
                return tokenIndex + 1;

            case "*" when scope.IsQuery && scope.Clause == Clause.Select && (tokenIndex == scope.ItemStart || _tokens[tokenIndex - 1].IsSymbol(".")):
                if (scope.InWriteSource)
                {
                    throw new QueryRejectedException(
                        "SELECT * can't be the source of an INSERT or UPDATE: it could copy masked columns. Name the columns.");
                }

                scope.SelectsStarOrMasked = true;
                return tokenIndex + 1;

            default:
                return tokenIndex + 1;
        }
    }

    /// <summary>Refuses ORDER BY a column position when the select list holds * or a masked column.</summary>
    private int OnNumber(int tokenIndex)
    {
        var scope = Current;
        if (scope.IsQuery && scope.Clause == Clause.OrderBy && scope.SelectsStarOrMasked
            && (_tokens[tokenIndex - 1].IsWord("BY") || _tokens[tokenIndex - 1].IsSymbol(",")))
        {
            throw new QueryRejectedException(
                "ORDER BY a column number isn't allowed when the query returns * or a masked column: sorting on a masked " +
                "column reveals its values. Order by an unmasked column's name instead.");
        }

        return tokenIndex + 1;
    }

    /// <summary>Opens a scope for a parenthesis, judging what it holds from its neighbours.</summary>
    private int OpenParenthesis(int tokenIndex)
    {
        var previous = tokenIndex > 0 ? _tokens[tokenIndex - 1] : SqlToken.None;
        var next = tokenIndex + 1 < _tokens.Count ? _tokens[tokenIndex + 1] : SqlToken.None;

        if (next.IsWord("WITH"))
        {
            throw new QueryRejectedException("WITH is only allowed at the start of the statement.");
        }

        var kind = next.IsWord("SELECT") ? (previous.IsWord("EXISTS") ? ScopeKind.Exists : previous.IsWord("IN") ? ScopeKind.InSubquery : ScopeKind.Scalar)
            : previous.IsWord("IN") ? ScopeKind.InList
            : previous.IsWord("OVER") ? ScopeKind.Window
            : previous.IsWord("VALUES") || (previous.IsSymbol(",") && Current.Clause == Clause.Values) ? ScopeKind.ValuesRow
            : SqlKeywords.IsName(previous) || previous.IsWord("LEFT") || previous.IsWord("RIGHT") ? ScopeKind.Function
            : ScopeKind.Group;

        if (kind == ScopeKind.ValuesRow && _insertColumns is not null)
        {
            CheckValuesRow(tokenIndex);
        }

        return Push(kind, tokenIndex, kind == ScopeKind.Function ? previous.Text : null);
    }

    private int Push(ScopeKind kind, int open, string? functionName = null)
    {
        var parent = Current;

        // A subquery feeds what is being written when its parent does, or when it sits in SET or VALUES.
        // EXISTS only tests for rows, so nothing it selects is copied.
        var inWriteSource = kind != ScopeKind.Exists
            && (parent.InWriteSource || parent.Effective.Clause is Clause.Set or Clause.Values);

        _scopes.Push(new Scope(kind, open, inWriteSource, functionName, parent));
        return open + 1;
    }

    // ---- Tables, aliases and hints ----

    /// <summary>Reads a table (with alias and hint) or opens a subquery at a FROM/JOIN position.</summary>
    private int ReadTableSource(int tokenIndex)
    {
        if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsSymbol("("))
        {
            if (tokenIndex + 1 < _tokens.Count && _tokens[tokenIndex + 1].IsWord("SELECT"))
            {
                return Push(ScopeKind.Derived, tokenIndex);
            }

            throw new QueryRejectedException("Only a subquery (SELECT ...) may appear in parentheses after FROM or JOIN.");
        }

        var end = ReadTableName(tokenIndex, "FROM or JOIN");
        if (end + 1 < _tokens.Count && _tokens[end + 1].IsSymbol("("))
        {
            throw new QueryRejectedException(
                "Table-valued functions aren't allowed after FROM or JOIN: they can read files or other sources Masque can't trace.");
        }

        if (!(end == tokenIndex && _cteNames.Contains(_tokens[tokenIndex].Text)))
        {
            _tables.Add(ToTable(tokenIndex, end));
        }

        return SkipHint(SkipAlias(end + 1));
    }

    /// <summary>Reads a table name of one or two parts and returns its last token's index.</summary>
    private int ReadTableName(int tokenIndex, string after)
    {
        if (tokenIndex >= _tokens.Count || !SqlKeywords.IsName(_tokens[tokenIndex]))
        {
            throw new QueryRejectedException($"Expected a table name after {after}.");
        }

        var end = ChainEnd(_tokens, tokenIndex);
        if (end - tokenIndex > 2)
        {
            throw new QueryRejectedException(
                "Names with a database or server part aren't allowed: Masque queries one database. Use schema.table or table.");
        }

        return end;
    }

    private TableReference ToTable(int start, int end) =>
        end == start ? new TableReference(null, _tokens[start].Text) : new TableReference(_tokens[start].Text, _tokens[end].Text);

    /// <summary>Skips an alias (<c>AS name</c> or <c>name</c>) and refuses a column list after it.</summary>
    private int SkipAlias(int tokenIndex)
    {
        if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsWord("AS"))
        {
            if (tokenIndex + 1 >= _tokens.Count || !SqlKeywords.IsName(_tokens[tokenIndex + 1]))
            {
                throw new QueryRejectedException("AS needs a name after it.");
            }

            _aliases.Add(_tokens[tokenIndex + 1].Text);
            tokenIndex += 2;
        }
        else if (tokenIndex < _tokens.Count && SqlKeywords.IsName(_tokens[tokenIndex]))
        {
            _aliases.Add(_tokens[tokenIndex].Text);
            tokenIndex++;
        }

        if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsSymbol("("))
        {
            throw new QueryRejectedException(
                "Column lists after an alias aren't supported; name the columns inside the subquery with AS instead.");
        }

        return tokenIndex;
    }

    /// <summary>Skips a SQL Server table hint such as <c>WITH (NOLOCK)</c>; hints don't read data.</summary>
    private int SkipHint(int tokenIndex) =>
        tokenIndex + 1 < _tokens.Count && _tokens[tokenIndex].IsWord("WITH") && _tokens[tokenIndex + 1].IsSymbol("(") ? _matchingParenthesis[tokenIndex + 1] + 1 : tokenIndex;

    /// <summary>Skips <c>TOP n</c>, <c>TOP (n)</c> and <c>PERCENT</c>.</summary>
    private int SkipTop(int tokenIndex)
    {
        if (tokenIndex >= _tokens.Count || !_tokens[tokenIndex].IsWord("TOP"))
        {
            return tokenIndex;
        }

        tokenIndex++;
        if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsSymbol("("))
        {
            tokenIndex = _matchingParenthesis[tokenIndex] + 1;
        }
        else if (tokenIndex < _tokens.Count && _tokens[tokenIndex].Kind is SqlTokenKind.Number or SqlTokenKind.Parameter)
        {
            tokenIndex++;
        }

        return tokenIndex < _tokens.Count && _tokens[tokenIndex].IsWord("PERCENT") ? tokenIndex + 1 : tokenIndex;
    }

    /// <summary>Skips DISTINCT, ALL and TOP ... [WITH TIES] at the start of a select list.</summary>
    private int SkipSelectModifiers(int tokenIndex)
    {
        while (tokenIndex < _tokens.Count)
        {
            if (_tokens[tokenIndex].IsWord("DISTINCT") || _tokens[tokenIndex].IsWord("ALL"))
            {
                tokenIndex++;
            }
            else if (_tokens[tokenIndex].IsWord("TOP"))
            {
                tokenIndex = SkipTop(tokenIndex);
                if (tokenIndex + 1 < _tokens.Count && _tokens[tokenIndex].IsWord("WITH") && _tokens[tokenIndex + 1].IsWord("TIES"))
                {
                    tokenIndex += 2;
                }
            }
            else
            {
                break;
            }
        }

        return tokenIndex;
    }

    /// <summary>Checks a <c>USING (a, b)</c> join list, which may not name a masked column.</summary>
    private int SkipUsingList(int tokenIndex)
    {
        if (tokenIndex >= _tokens.Count || !_tokens[tokenIndex].IsSymbol("("))
        {
            throw new QueryRejectedException("USING needs a list of columns in parentheses.");
        }

        for (var listTokenIndex = tokenIndex + 1; listTokenIndex < _matchingParenthesis[tokenIndex]; listTokenIndex++)
        {
            if (_maskedColumns.ContainsKey(_tokens[listTokenIndex].Text) && SqlKeywords.IsName(_tokens[listTokenIndex]))
            {
                throw Refuse(_tokens[listTokenIndex].Text, "can't be joined with USING (it merges the column from both tables); write ON a.col = b.col instead");
            }
        }

        return _matchingParenthesis[tokenIndex] + 1;
    }

    // ---- Helpers ----

    private int SetClause(Scope scope, string word, Clause clause, int next)
    {
        RequireQueryScope(scope, word);
        scope.Clause = clause;
        return next;
    }

    private static void RequireQueryScope(Scope scope, string word)
    {
        if (!scope.IsQuery)
        {
            throw new QueryRejectedException($"{word} isn't allowed inside a function call or plain parentheses.");
        }
    }

    private void RequireBy(int tokenIndex, string word)
    {
        if (tokenIndex + 1 >= _tokens.Count || !_tokens[tokenIndex + 1].IsWord("BY"))
        {
            throw new QueryRejectedException($"{word} must be followed by BY.");
        }
    }

    /// <summary>The last index of a dotted name such as <c>dbo.People</c> or <c>[p].[SSN]</c> starting at <paramref name="tokenIndex"/>.</summary>
    private static int ChainEnd(List<SqlToken> tokens, int tokenIndex)
    {
        var end = tokenIndex;
        while (end + 2 < tokens.Count && tokens[end + 1].IsSymbol(".")
            && tokens[end + 2].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedName)
        {
            end += 2;
        }

        return end;
    }

    /// <summary>Pairs each parenthesis with its partner; refuses unbalanced ones.</summary>
    private static int[] MatchParentheses(List<SqlToken> tokens)
    {
        var matchingParenthesis = new int[tokens.Count];
        var open = new Stack<int>();

        for (var i = 0; i < tokens.Count; i++)
        {
            matchingParenthesis[i] = -1;
            if (tokens[i].IsSymbol("("))
            {
                open.Push(i);
            }
            else if (tokens[i].IsSymbol(")"))
            {
                if (open.Count == 0)
                {
                    throw Unbalanced();
                }

                var start = open.Pop();
                matchingParenthesis[start] = i;
                matchingParenthesis[i] = start;
            }
        }

        return open.Count == 0 ? matchingParenthesis : throw Unbalanced();

        static QueryRejectedException Unbalanced() => new("The query's parentheses don't balance.");
    }

    /// <summary>What a walk found.</summary>
    /// <param name="Kind">The statement's kind.</param>
    /// <param name="Tables">The tables it touches.</param>
    /// <param name="TokenFilters">Literals compared with masked columns.</param>
    /// <param name="WrittenValues">Literals and named parameters a write stores.</param>
    internal sealed record WalkResult(
        StatementKind Kind, IReadOnlyList<TableReference> Tables, IReadOnlyList<TokenFilter> TokenFilters, IReadOnlyList<WrittenValue> WrittenValues);

    /// <summary>One level of parentheses (or the whole statement) and what has been seen in it.</summary>
    private sealed class Scope(ScopeKind kind, int open, bool inWriteSource, string? functionName, Scope? parent)
    {
        public ScopeKind Kind { get; } = kind;

        /// <summary>The index of the opening parenthesis; -1 for the whole statement.</summary>
        public int Open { get; } = open;

        public string? FunctionName { get; } = functionName;

        public Scope? Parent { get; } = parent;

        /// <summary>Whether what this scope selects ends up written to a table.</summary>
        public bool InWriteSource { get; set; } = inWriteSource;

        public Clause Clause { get; set; }

        /// <summary>The index where the current select-list or SET item starts.</summary>
        public int ItemStart { get; set; } = -1;

        /// <summary>Between WHEN and THEN of a CASE.</summary>
        public bool InWhen { get; set; }

        public bool HasSelect { get; set; }

        public bool SelectsStarOrMasked { get; set; }

        /// <summary>Whether this scope is a whole query with its own clauses.</summary>
        public bool IsQuery => Kind is ScopeKind.Root or ScopeKind.Cte or ScopeKind.Derived
            or ScopeKind.Exists or ScopeKind.InSubquery or ScopeKind.Scalar;

        /// <summary>The nearest scope that isn't a plain group: plain parentheses take their clause from outside.</summary>
        public Scope Effective
        {
            get
            {
                var scope = this;
                while (scope.Kind == ScopeKind.Group && scope.Parent is not null)
                {
                    scope = scope.Parent;
                }

                return scope;
            }
        }
    }
}
