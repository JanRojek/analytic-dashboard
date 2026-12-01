using System.Text.Json.Serialization;

namespace AnalyticDashboard.Domain.ValueObjects;

public sealed record CsvImportColumn(string Name, string Type);

public sealed class CsvImportPlan
{
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        "VARCHAR", "BOOLEAN", "TINYINT", "SMALLINT", "INTEGER", "BIGINT",
        "HUGEINT", "UTINYINT", "USMALLINT", "UINTEGER", "UBIGINT", "UHUGEINT",
        "FLOAT", "DOUBLE", "DATE", "TIME", "TIMESTAMP", "TIMESTAMP_S",
        "TIMESTAMP_MS", "TIMESTAMP_NS", "TIMESTAMP WITH TIME ZONE", "TIMESTAMPTZ"
    };

    public CsvImportConfiguration Configuration { get; }

    public IReadOnlyList<CsvImportColumn> Columns { get; }

    public int? ValidatedRowCount { get; }

    [JsonConstructor]
    public CsvImportPlan(
        CsvImportConfiguration configuration,
        IReadOnlyList<CsvImportColumn> columns,
        int? validatedRowCount = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(columns);

        if (columns.Count is < 1 or > 512
            || columns.Any(column => column is null
                || string.IsNullOrWhiteSpace(column.Name)
                || column.Name.Contains('\0')
                || !IsSupportedType(column.Type))
            || columns.Select(column => column.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
        {
            throw new ArgumentException("Invalid CSV column schema.", nameof(columns));
        }

        if (configuration.ImportAllColumnsAsText
            && columns.Any(column => column.Type != "VARCHAR"))
        {
            throw new ArgumentException("Text mode requires VARCHAR columns.", nameof(columns));
        }

        if (validatedRowCount is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(validatedRowCount));
        }

        Configuration = configuration;
        Columns = Array.AsReadOnly(columns.ToArray());
        ValidatedRowCount = validatedRowCount;
    }

    public static bool IsSupportedType(string? type)
    {
        return type is not null && SupportedTypes.Contains(type);
    }

    public CsvImportPlan WithTypes(IReadOnlyList<string>? types)
    {
        if (types is null)
        {
            return new CsvImportPlan(Configuration, Columns);
        }

        if (types.Count != Columns.Count)
        {
            throw new ArgumentException("A type is required for every column.", nameof(types));
        }

        var columns = Columns.Select((column, index) => new CsvImportColumn(
            column.Name,
            types[index]
        )).ToArray();

        return new CsvImportPlan(Configuration, columns);
    }

    public CsvImportPlan WithValidation(int rowCount)
    {
        return new CsvImportPlan(Configuration, Columns, rowCount);
    }
}
