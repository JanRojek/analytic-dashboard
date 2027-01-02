using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvReadSql
{
    public static string Build(DelimitedTextImportPlan plan, string terminator, bool? hasHeader = null)
    {
        var configuration = plan.Configuration;
        var schema = string.Join(", ", plan.Columns.Select(
            column => $"{Literal(column.Name)}: {Literal(RequiresCheck(column.Type) ? "VARCHAR" : column.Type)}"
        ));

        return $$"""
            read_csv(
                $sourcePath,
                auto_detect = false,
                delim = {{Literal(configuration.Delimiter?.ToString() ?? "")}},
                max_line_size = {{DuckDbCsvRecordLimit.Bytes}},
                quote = {{Literal(configuration.Quote?.ToString() ?? "")}},
                escape = {{Literal(configuration.Escape?.ToString() ?? "")}},
                header = {{((hasHeader ?? configuration.HasHeader) ? "true" : "false")}},
                columns = { {{schema}} },
                skip = 0,
                comment = '',
                strict_mode = true,
                ignore_errors = false,
                null_padding = false,
                allow_quoted_nulls = false,
                parallel = false{{TerminatorArgument(terminator)}}
            )
            """;
    }

    internal static string DiagnosticHeader(DelimitedTextImportPlan plan)
    {
        var delimiter = plan.Configuration.Delimiter;
        var label = delimiter == 'A' ? "B" : "A";
        return string.Join(delimiter?.ToString() ?? "", Enumerable.Repeat(label, plan.Columns.Count));
    }

    public static bool RequiresCheck(string type) =>
        type == "BOOLEAN" || NumericConversion.IsNumeric(type) || ImportColumnSchema.IsTemporalType(type);

    public static string Identifier(string name) =>
        "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    internal static string TerminatorArgument(string terminator) => terminator switch
    {
        "\n" => @", new_line = '\n'",
        "\r" => @", new_line = '\r'",
        _ => throw new ArgumentOutOfRangeException(nameof(terminator))
    };

    private static string Literal(string value)
    {
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }
}
