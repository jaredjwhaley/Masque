namespace Masque.Core.Query;

/// <summary>
/// The masked-column rules. A masked column may be: selected as a whole column; compared with =, &lt;&gt;, IN (...)
/// or IS [NOT] NULL against a literal, parameter, NULL or another masked column (in WHERE, ON, HAVING or a CASE WHEN);
/// grouped; counted; or written, as an UPDATE's SET target or an INSERT column, with a single supplied value. Anything
/// else could reveal part of a value (sorting, patterns, ranges, functions, arithmetic) or copy it somewhere unmasked,
/// so it is refused.
/// </summary>
internal sealed partial class SqlWalker
{
    private static readonly HashSet<string> EqualityOperators = ["=", "==", "<>", "!="];

    private static readonly HashSet<string> PatternWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "LIKE", "ILIKE", "GLOB", "REGEXP", "MATCH", "SIMILAR",
    };

    private static readonly HashSet<string> RangeOperators = ["<", ">", "<=", ">="];

    /// <summary>Words that can come right before a comparison.</summary>
    private static readonly HashSet<string> ConditionStarts = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "ON", "HAVING", "AND", "OR", "NOT", "WHEN",
    };

    /// <summary>Words that can come right after a comparison.</summary>
    private static readonly HashSet<string> ConditionEnds = new(StringComparer.OrdinalIgnoreCase)
    {
        "AND", "OR", "THEN", "GROUP", "ORDER", "HAVING", "LIMIT", "OFFSET", "FETCH", "WINDOW", "WHERE",
        "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "NATURAL", "OUTER", "APPLY",
    };

    /// <summary>Words that can come right after a GROUP BY item.</summary>
    private static readonly HashSet<string> GroupItemEnds = new(StringComparer.OrdinalIgnoreCase)
    {
        "HAVING", "ORDER", "LIMIT", "OFFSET", "FETCH", "WINDOW",
    };

    /// <summary>Handles a name: a function, an alias, an unmasked column (ignored) or a masked column (checked).</summary>
    private int OnName(int tokenIndex)
    {
        var end = ChainEnd(_tokens, tokenIndex);

        if (end + 1 < _tokens.Count && _tokens[end + 1].IsSymbol("("))
        {
            return end + 1; // A function's name; the parenthesis opens its scope.
        }

        if (tokenIndex > 0 && _tokens[tokenIndex - 1].IsWord("AS"))
        {
            return end + 1; // An alias being defined, or a type in CAST(x AS type).
        }

        var column = _tokens[end].Text;
        return _maskedColumns.TryGetValue(column, out var type) ? CheckMasked(tokenIndex, end, column, type) : end + 1;
    }

    /// <summary>Allows a masked column reference at <paramref name="start"/>..<paramref name="end"/> or refuses it.</summary>
    private int CheckMasked(int start, int end, string column, SensitiveDataType type)
    {
        var scope = Current;
        var effective = scope.Effective;

        // An UPDATE's SET target: the caller may write it, with a single value they supply.
        if (scope.Kind == ScopeKind.Root && scope.Clause == Clause.Set && start == scope.ItemStart
            && end + 1 < _tokens.Count && _tokens[end + 1].IsSymbol("="))
        {
            var value = end + 2;
            if (!IsSingleValue(value, value) || !IsSetItemEnd(value + 1))
            {
                throw Refuse(column, SingleValueRule);
            }

            RecordWritten(value, type);
            return value + 1;
        }

        // A whole column in a select list.
        if (scope.Kind is ScopeKind.Root or ScopeKind.Cte or ScopeKind.Derived or ScopeKind.Exists
            && scope.Clause == Clause.Select && start == scope.ItemStart)
        {
            if (scope.InWriteSource)
            {
                throw Refuse(column, "can't be copied into another table or column");
            }

            var after = SelectItemEnd(end + 1);
            if (after >= 0)
            {
                scope.SelectsStarOrMasked = true;
                return after;
            }
        }

        // A GROUP BY item.
        if (scope.IsQuery && scope.Clause == Clause.GroupBy
            && (_tokens[start - 1].IsWord("BY") || _tokens[start - 1].IsSymbol(","))
            && (end + 1 >= _tokens.Count || _tokens[end + 1].IsSymbol(",") || _tokens[end + 1].IsSymbol(")") || IsWordIn(_tokens[end + 1], GroupItemEnds)))
        {
            return end + 1;
        }

        // COUNT(col) or COUNT(DISTINCT col).
        if (scope.Kind == ScopeKind.Function && string.Equals(scope.FunctionName, "COUNT", StringComparison.OrdinalIgnoreCase)
            && end + 1 == _matchingParenthesis[scope.Open]
            && (start - 1 == scope.Open || (start - 2 == scope.Open && _tokens[start - 1].IsWord("DISTINCT"))))
        {
            return end + 1;
        }

        var compared = TryComparison(start, end, column, type, effective);
        return compared >= 0 ? compared : throw Refuse(column, Reason(scope, effective, start, end));
    }

    /// <summary>The index after a select item's optional alias, or -1 when the item doesn't end there.</summary>
    private int SelectItemEnd(int tokenIndex)
    {
        if (IsSelectItemBoundary(tokenIndex))
        {
            return tokenIndex;
        }

        if (tokenIndex < _tokens.Count && _tokens[tokenIndex].IsWord("AS"))
        {
            return tokenIndex + 1 < _tokens.Count && SqlKeywords.IsName(_tokens[tokenIndex + 1]) && IsSelectItemBoundary(tokenIndex + 2) ? tokenIndex + 2 : -1;
        }

        return tokenIndex < _tokens.Count && SqlKeywords.IsName(_tokens[tokenIndex]) && IsSelectItemBoundary(tokenIndex + 1) ? tokenIndex + 1 : -1;
    }

    private bool IsSelectItemBoundary(int tokenIndex) =>
        tokenIndex >= _tokens.Count || _tokens[tokenIndex].IsSymbol(",") || _tokens[tokenIndex].IsSymbol(")") || _tokens[tokenIndex].IsWord("FROM");

    /// <summary>
    /// Allows <c>col OP value</c>, <c>value OP col</c>, <c>col IS [NOT] NULL</c> and <c>col [NOT] IN (values)</c>
    /// as a whole condition, and records string literals as token filters.
    /// </summary>
    /// <returns>The index after the condition, or -1 when it isn't one of those.</returns>
    private int TryComparison(int start, int end, string column, SensitiveDataType type, Scope effective)
    {
        if (!(effective.Clause is Clause.Where or Clause.On or Clause.Having || effective.InWhen))
        {
            return -1;
        }

        var literals = new List<int>();

        // Masked column on the left.
        if (IsConditionStart(start - 1))
        {
            var last = ReadRightSide(end + 1, column, literals);
            if (last >= 0 && IsConditionEnd(last + 1, effective))
            {
                // After = or <> the one literal is the whole right side; after IN the literals are list items.
                var comparison = IsEqualityOperator(_tokens[end + 1]) ? Comparison(start, last, start, end, _tokens[end + 1]) : null;
                AddFilters(literals, type, comparison);
                return last + 1;
            }

            literals.Clear();
        }

        // Masked column on the right of = or <>.
        if (start >= 2 && IsEqualityOperator(_tokens[start - 1]))
        {
            var first = ReadLeftOperand(start - 2, literals);
            if (first >= 0 && IsConditionStart(first - 1) && IsConditionEnd(end + 1, effective))
            {
                AddFilters(literals, type, Comparison(first, end, start, end, _tokens[start - 1]));
                return end + 1;
            }
        }

        return -1;
    }

    /// <summary>Describes an equality condition by character positions: the whole condition and its masked column.</summary>
    /// <param name="first">The condition's first token.</param>
    /// <param name="last">The condition's last token.</param>
    /// <param name="columnFirst">The masked column's first token (its qualifier, if any).</param>
    /// <param name="columnLast">The masked column's last token.</param>
    /// <param name="operatorToken">The equality operator.</param>
    private TokenComparison Comparison(int first, int last, int columnFirst, int columnLast, SqlToken operatorToken)
    {
        var start = _tokens[first].Start;
        var columnStart = _tokens[columnFirst].Start;
        return new TokenComparison(
            start,
            _tokens[last].Start + _tokens[last].Length - start,
            columnStart,
            _tokens[columnLast].Start + _tokens[columnLast].Length - columnStart,
            Negated: operatorToken.Text is "<>" or "!=");
    }

    /// <summary>Reads the operator and right side after a masked column; returns the condition's last index or -1.</summary>
    private int ReadRightSide(int tokenIndex, string column, List<int> literals)
    {
        if (tokenIndex >= _tokens.Count)
        {
            return -1;
        }

        if (IsEqualityOperator(_tokens[tokenIndex]))
        {
            return ReadRightOperand(tokenIndex + 1, literals);
        }

        if (_tokens[tokenIndex].IsWord("IS"))
        {
            var nullKeywordIndex = _tokens.Count > tokenIndex + 1 && _tokens[tokenIndex + 1].IsWord("NOT") ? tokenIndex + 2 : tokenIndex + 1;
            return nullKeywordIndex < _tokens.Count && _tokens[nullKeywordIndex].IsWord("NULL") ? nullKeywordIndex : -1;
        }

        var inKeywordIndex = _tokens[tokenIndex].IsWord("NOT") ? tokenIndex + 1 : tokenIndex;
        return inKeywordIndex < _tokens.Count && _tokens[inKeywordIndex].IsWord("IN") ? ReadInList(inKeywordIndex + 1, column, literals) : -1;
    }

    /// <summary>A value, or another masked column, after an equality operator; returns its last index or -1.</summary>
    private int ReadRightOperand(int tokenIndex, List<int> literals)
    {
        if (tokenIndex >= _tokens.Count)
        {
            return -1;
        }

        if (IsValue(_tokens[tokenIndex]))
        {
            literals.Add(tokenIndex);
            return tokenIndex;
        }

        if (!SqlKeywords.IsName(_tokens[tokenIndex]))
        {
            return -1;
        }

        var last = ChainEnd(_tokens, tokenIndex);
        var isFunction = last + 1 < _tokens.Count && _tokens[last + 1].IsSymbol("(");
        return !isFunction && _maskedColumns.ContainsKey(_tokens[last].Text) ? last : -1;
    }

    /// <summary>A value, or another masked column, ending at <paramref name="tokenIndex"/>; returns its first index or -1.</summary>
    private int ReadLeftOperand(int tokenIndex, List<int> literals)
    {
        if (IsValue(_tokens[tokenIndex]))
        {
            literals.Add(tokenIndex);
            return tokenIndex;
        }

        if (_tokens[tokenIndex].Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedName) || !_maskedColumns.ContainsKey(_tokens[tokenIndex].Text))
        {
            return -1;
        }

        var first = tokenIndex;
        while (first >= 2 && _tokens[first - 1].IsSymbol(".") && _tokens[first - 2].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedName)
        {
            first -= 2;
        }

        return SqlKeywords.IsName(_tokens[first]) ? first : -1;
    }

    /// <summary>A parenthesised list of values after IN; returns the closing parenthesis's index or -1.</summary>
    private int ReadInList(int open, string column, List<int> literals)
    {
        if (open >= _tokens.Count || !_tokens[open].IsSymbol("("))
        {
            return -1;
        }

        if (open + 1 < _tokens.Count && (_tokens[open + 1].IsWord("SELECT") || _tokens[open + 1].IsWord("WITH")))
        {
            throw Refuse(column, "can't be compared with IN (SELECT ...), which would compare it with whatever the subquery " +
                "returns; use EXISTS or a JOIN on = instead");
        }

        var close = _matchingParenthesis[open];
        if (close == open + 1)
        {
            return -1;
        }

        for (var groupTokenIndex = open + 1; groupTokenIndex < close; groupTokenIndex++)
        {
            var isValuePosition = (groupTokenIndex - open) % 2 == 1;
            if (isValuePosition && !IsValue(_tokens[groupTokenIndex]))
            {
                return -1;
            }

            if (!isValuePosition && !_tokens[groupTokenIndex].IsSymbol(","))
            {
                return -1;
            }

            if (isValuePosition)
            {
                literals.Add(groupTokenIndex);
            }
        }

        return close;
    }

    /// <summary>
    /// Records the string literals and named parameters among <paramref name="indexes"/> as token filters, with the
    /// equality condition they belong to (null for IN-list items). Positional <c>?</c> parameters are skipped: they
    /// have no name to find their value by.
    /// </summary>
    private void AddFilters(List<int> indexes, SensitiveDataType type, TokenComparison? comparison)
    {
        foreach (var token in indexes.Select(index => _tokens[index]))
        {
            var kind = token.Kind switch
            {
                SqlTokenKind.String => TokenFilterKind.Literal,
                SqlTokenKind.Parameter when !token.Text.StartsWith('?') => TokenFilterKind.Parameter,
                _ => (TokenFilterKind?)null,
            };

            if (kind is not null)
            {
                _filters.Add(new TokenFilter(token.Text, kind.Value, type, token.Start, token.Length, comparison));
            }
        }
    }

    /// <summary>
    /// Matches one VALUES row to the INSERT's column list: it must give one value per column, and each masked column's
    /// value must be a single supplied value, recorded with the column's type.
    /// </summary>
    /// <param name="open">The row's opening parenthesis.</param>
    private void CheckValuesRow(int open)
    {
        var columns = _insertColumns!;
        var items = new List<(int First, int Last)>();
        var close = _matchingParenthesis[open];
        if (close > open + 1)
        {
            var first = open + 1;
            for (var groupTokenIndex = open + 1; groupTokenIndex < close; groupTokenIndex++)
            {
                if (_tokens[groupTokenIndex].IsSymbol("("))
                {
                    groupTokenIndex = _matchingParenthesis[groupTokenIndex]; // Skip a nested group, function call or subquery whole.
                }
                else if (_tokens[groupTokenIndex].IsSymbol(","))
                {
                    items.Add((first, groupTokenIndex - 1));
                    first = groupTokenIndex + 1;
                }
            }

            items.Add((first, close - 1));
        }

        if (items.Count != columns.Count)
        {
            throw new QueryRejectedException("Each VALUES row needs one value per listed column, in the same order.");
        }

        for (var columnIndex = 0; columnIndex < columns.Count; columnIndex++)
        {
            if (columns[columnIndex].Type is not { } type)
            {
                continue;
            }

            var (itemFirst, itemLast) = items[columnIndex];
            if (!IsSingleValue(itemFirst, itemLast))
            {
                throw Refuse(columns[columnIndex].Name, SingleValueRule);
            }

            RecordWritten(itemFirst, type);
        }
    }

    /// <summary>
    /// Whether <paramref name="first"/>..<paramref name="last"/> is one supplied value a masked column may be written
    /// with: a string, a number, NULL or a named parameter. A positional <c>?</c> is not: its value can't be found by
    /// name, so a token in it couldn't be swapped for its real value.
    /// </summary>
    private bool IsSingleValue(int first, int last) =>
        first == last && first < _tokens.Count && IsValue(_tokens[first])
        && !(_tokens[first].Kind == SqlTokenKind.Parameter && _tokens[first].Text.StartsWith('?'));

    /// <summary>Whether a SET item ends at <paramref name="tokenIndex"/>: the next item, WHERE, FROM or the end.</summary>
    private bool IsSetItemEnd(int tokenIndex) =>
        tokenIndex >= _tokens.Count || _tokens[tokenIndex].IsSymbol(",") || _tokens[tokenIndex].IsWord("WHERE") || _tokens[tokenIndex].IsWord("FROM");

    private const string SingleValueRule =
        "can only be written with a single value: a quoted value, a number, NULL or a named parameter (@name). That " +
        "lets Masque swap a token for its real value, and keeps other columns from being copied into it";

    private bool IsConditionStart(int tokenIndex)
    {
        if (tokenIndex < 0)
        {
            return false;
        }

        // An opening parenthesis counts only when it is a plain group the column sits directly in.
        return IsWordIn(_tokens[tokenIndex], ConditionStarts)
            || (_tokens[tokenIndex].IsSymbol("(") && Current.Kind == ScopeKind.Group && Current.Open == tokenIndex);
    }

    private bool IsConditionEnd(int tokenIndex, Scope effective) =>
        tokenIndex >= _tokens.Count
        || _tokens[tokenIndex].IsSymbol(")")
        || (_tokens[tokenIndex].IsSymbol(",") && effective.Clause == Clause.On)
        || IsWordIn(_tokens[tokenIndex], ConditionEnds);

    private static bool IsValue(SqlToken token) =>
        token.Kind is SqlTokenKind.String or SqlTokenKind.Number or SqlTokenKind.Parameter || token.IsWord("NULL");

    private static bool IsEqualityOperator(SqlToken token) =>
        token.Kind == SqlTokenKind.Symbol && EqualityOperators.Contains(token.Text);

    private static bool IsWordIn(SqlToken token, HashSet<string> words) =>
        token.Kind == SqlTokenKind.Word && words.Contains(token.Text);

    /// <summary>Explains, without quoting any value, why a masked column use was refused.</summary>
    private string Reason(Scope scope, Scope effective, int start, int end)
    {
        var next = end + 1 < _tokens.Count ? _tokens[end + 1] : SqlToken.None;
        var afterNot = next.IsWord("NOT") && end + 2 < _tokens.Count ? _tokens[end + 2] : next;

        if (effective.Clause == Clause.Set)
        {
            return "can't be copied into another column";
        }

        if (effective.Clause == Clause.Values || scope.InWriteSource)
        {
            return "can't be copied into another table or column";
        }

        if (effective.Clause == Clause.OrderBy)
        {
            return "can't be sorted on (ORDER BY, PARTITION BY or a window), because the order reveals its values";
        }

        if (scope.Kind == ScopeKind.Function)
        {
            return $"can't be passed to {scope.FunctionName?.ToUpperInvariant()}(): only COUNT is allowed, because other " +
                "functions can reveal part of the value";
        }

        if (IsWordIn(afterNot, PatternWords))
        {
            return "can't be pattern-matched (LIKE, GLOB and similar), because a pattern reveals part of the value";
        }

        if (afterNot.IsWord("BETWEEN") || (afterNot.Kind == SqlTokenKind.Symbol && RangeOperators.Contains(afterNot.Text)))
        {
            return "can't be range-compared (<, >, BETWEEN), because ranges reveal the value one step at a time";
        }

        return "can only be selected as a whole column, compared with =, <>, IN (...) or IS NULL against a value, a " +
            "parameter or another masked column, grouped, counted, or joined on with =";
    }

    private static QueryRejectedException Refuse(string column, string reason) => new($"Masked column {column} {reason}.");
}
