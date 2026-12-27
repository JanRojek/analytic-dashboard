namespace AnalyticDashboard.Domain.ValueObjects;

public static class ImportColumnSchema
{
    public const int MaxColumns = 512;

    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        "VARCHAR", "BOOLEAN", "TINYINT", "SMALLINT", "INTEGER", "BIGINT",
        "UTINYINT", "USMALLINT", "UINTEGER", "UBIGINT",
        "FLOAT", "DOUBLE", "DATE", "TIME", "TIMESTAMP", "TIMESTAMP_S",
        "TIMESTAMP_MS", "TIMESTAMP_NS", "TIMESTAMP WITH TIME ZONE", "TIMESTAMPTZ"
    };

    public static bool IsSupportedType(string? type)
    {
        return type is not null && (SupportedTypes.Contains(type)
            || DecimalType.TryParse(type, out var decimalType) && type == decimalType.ToString());
    }

    public static bool IsTemporalType(string type) =>
        type is "DATE" or "TIME" or "TIMESTAMP" or "TIMESTAMP_S" or "TIMESTAMP_MS" or "TIMESTAMP_NS"
            or "TIMESTAMPTZ" or "TIMESTAMP WITH TIME ZONE";

    public static bool IsRetiredType(string? type) => type is "HUGEINT" or "UHUGEINT";

    public static bool HasSupportedTypes(IReadOnlyList<ImportColumnDefinition> columns) =>
        columns.All(column => IsSupportedType(column.Type));

    public static void Validate(IReadOnlyList<ImportColumnDefinition?> columns) =>
        Validate(columns, allowRetiredTypes: false);

    // Persisted plans must remain readable so the worker can reject them individually.
    internal static void ValidateStored(IReadOnlyList<ImportColumnDefinition?> columns) =>
        Validate(columns, allowRetiredTypes: true);

    private static void Validate(IReadOnlyList<ImportColumnDefinition?> columns, bool allowRetiredTypes)
    {
        ArgumentNullException.ThrowIfNull(columns);

        if (columns.Count is < 1 or > MaxColumns)
        {
            throw new ArgumentException("Invalid column count.", nameof(columns));
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var column in columns)
        {
            if (column is null
                || string.IsNullOrWhiteSpace(column.Name)
                || column.Name.Contains('\0')
                || !(IsSupportedType(column.Type)
                    || allowRetiredTypes && IsRetiredType(column.Type))
                || column.DateFormat is not null && (!IsTemporalType(column.Type) || column.Type == "TIME"
                    || column.DateFormat is not ("yyyy-MM-dd" or "dd.MM.yyyy" or "dd/MM/yyyy" or "MM/dd/yyyy"))
                || !names.Add(column.Name))
            {
                throw new ArgumentException("Invalid column schema.", nameof(columns));
            }
        }
    }

    internal static IReadOnlyList<ImportColumnDefinition> ApplyTypes(
        IReadOnlyList<ImportColumnDefinition> columns,
        IReadOnlyList<string>? types,
        IReadOnlyList<string?>? dateFormats)
    {
        if (types is not null && types.Count != columns.Count
            || dateFormats is not null && dateFormats.Count != columns.Count)
        {
            throw new ArgumentException("A type is required for every column.", nameof(types));
        }

        var selected = columns.Select((column, index) =>
        {
            var type = types is null ? column.Type : types[index];
            return column with
            {
                Type = DecimalType.TryParse(type, out var decimalType) ? decimalType.ToString() : type,
                DateFormat = dateFormats is not null ? dateFormats[index]
                    : type == column.Type ? column.DateFormat : null
            };
        }).ToArray();

        Validate(selected);

        return selected;
    }
}
