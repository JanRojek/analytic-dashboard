using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.DuckDb;

internal sealed record DuckDbColumn(string Name, string DuckDbType)
{
    private DecimalType? Decimal => DecimalType.TryParse(DuckDbType, out var type) ? type : null;

    public bool IsDecimal => Decimal is not null;

    public bool IsExact => IsDecimal || DuckDbType is "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT"
        or "UTINYINT" or "USMALLINT" or "UINTEGER" or "UBIGINT";

    public int Scale => Decimal?.Scale ?? 0;

    // With at most Int32.MaxValue rows, 28 digits plus the row count fit in 38 digits.
    // For wider columns sum the unscaled integers, since even two inputs can overflow.
    public bool NeedsWideSum => Decimal is { Precision: > 28 };

    public string SumExpression => NeedsWideSum
        ? $"SUM(CAST(replace(CAST({QuotedName} AS VARCHAR), '.', '') AS BIGNUM))"
        : $"SUM({QuotedName})";

    public string QuotedName => $"\"{Name.Replace("\"", "\"\"")}\"";

    public bool IsTemporal => ImportColumnSchema.IsTemporalType(DuckDbType);

    public string AsText(string expression) => DuckDbType switch
    {
        "TIMESTAMP WITH TIME ZONE" or "TIMESTAMPTZ" =>
            $"CASE WHEN isfinite({expression}) THEN "
            + $"replace(CAST(({expression} AT TIME ZONE 'UTC') AS VARCHAR), ' ', 'T') || 'Z' "
            + $"ELSE CAST({expression} AS VARCHAR) END",
        "TIMESTAMP" or "TIMESTAMP_MS" or "TIMESTAMP_S" or "TIMESTAMP_NS" =>
            $"replace(CAST({expression} AS VARCHAR), ' ', 'T')",
        _ => $"CAST({expression} AS VARCHAR)"
    };

    public bool IsNumeric() =>
        IsExact || DuckDbType is "HUGEINT" or "UHUGEINT" or "FLOAT" or "DOUBLE";
}
