using Masque.Core.Config;
using Masque.Core.Tables;

namespace Masque.Data;

/// <summary>A new column the gate has allowed, with what is needed to carry the table's review over once it is saved.</summary>
/// <param name="Table">The table's name, as the connection lists it.</param>
/// <param name="Column">The new column's header and value.</param>
/// <param name="Headers">The table's headers before the change.</param>
/// <param name="ReviewedConfig">The table's config, reviewed by a person.</param>
public sealed record AddColumnPlan(string Table, AddedColumn Column, IReadOnlyList<string> Headers, MaskConfig ReviewedConfig);
