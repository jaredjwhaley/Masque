using Masque.Core;
using Masque.Core.Config;
using Masque.Core.Policy;
using Masque.Core.Query;
using Masque.Data.Dialects;
using Masque.Data.Review;

namespace Masque.Data.Masking;

/// <summary>
/// Decides how each result column is masked, from where the database says it came from, that table's reviewed
/// config and what the caller may see raw. Anything it can't place is masked (fail closed).
/// </summary>
/// <param name="reviewer">Loads reviewed configs for source tables.</param>
internal sealed class ColumnPlanner(TableReviewer reviewer)
{
    /// <summary>Plans every visible column of a result.</summary>
    /// <param name="columns">The result's columns, with lineage.</param>
    /// <param name="session">The connection the result came from.</param>
    /// <param name="grant">What the caller may see raw.</param>
    /// <param name="statementReview">The statement's review, whose masked names cover computed copies of masked columns.</param>
    /// <returns>One plan per column, in order.</returns>
    /// <exception cref="ReviewRequiredException">A source table (one reached through a view, say) still needs review.</exception>
    public IReadOnlyList<ColumnMasking> Plan(IReadOnlyList<ResultColumn> columns, MasqueSession session, AccessGrant grant, StatementReview statementReview)
    {
        var pendingConfigs = new List<TableConfig>();
        var columnMaskings = columns.Select(column => PlanColumn(column, session, grant, statementReview, pendingConfigs)).ToList();
        return pendingConfigs.Count > 0 ? throw new ReviewRequiredException(pendingConfigs) : columnMaskings;
    }

    private ColumnMasking PlanColumn(ResultColumn column, MasqueSession session, AccessGrant grant, StatementReview statementReview, List<TableConfig> pendingConfigs)
    {
        if (!column.IsTraced)
        {
            return statementReview.MaskedNames.TryGetValue(column.Name, out var maskedType)
                ? new ColumnMasking(column.Name, MaskAction.Tokenize, maskedType, "computed from a masked column")
                : new ColumnMasking(column.Name, MaskAction.CheckComputed, SensitiveDataType.FreeText,
                    "computed value; numbers pass, text is masked as free text", grant.Requirements);
        }

        var table = session.FindListed(column.Table!);
        if (table is null)
        {
            return new ColumnMasking(column.Name, MaskAction.Tokenize, SensitiveDataType.FreeText,
                "its source table isn't one the database lists; masked as free text");
        }

        var config = reviewer.Reviewed(session, table, pendingConfigs);
        if (config is null)
        {
            return new ColumnMasking(column.Name, MaskAction.Tokenize, SensitiveDataType.FreeText, "source table awaits review");
        }

        // CategoryFor returns FreeText for a column missing from the config, so unknown columns fail closed too.
        var type = config.CategoryFor(column.Column!);
        var source = $"from {table.Qualified}.{column.Column}";

        // A type the caller's privacy standards let stay (a diagnosis code under HIPAA alone) passes, but each value is
        // still checked, so one stray SSN in it is masked.
        if (!grant.Requirements.Masks(type))
        {
            return new ColumnMasking(column.Name, MaskAction.CheckValues, type,
                $"{source}; reviewed as {type}, which {string.Join(", ", grant.Standards.Order())} let stay; values checked", grant.Requirements);
        }

        return grant.Shows(type)
            ? new ColumnMasking(column.Name, MaskAction.PassThrough, type, $"{source}; {type} is shown raw by policy")
            : new ColumnMasking(column.Name, MaskAction.Tokenize, type, $"{source}; masked as {type}");
    }
}
