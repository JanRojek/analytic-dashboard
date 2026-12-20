using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvReadSql
{
    public static string Build(DelimitedTextImportPlan plan, string terminator)
    {
        var configuration = plan.Configuration;
        var schema = string.Join(", ", plan.Columns.Select(
            column => $"{Literal(column.Name)}: {Literal(column.Type)}"
        ));

        return $$"""
            read_csv(
                $sourcePath,
                auto_detect = false,
                delim = {{Literal(configuration.Delimiter?.ToString() ?? "")}},
                max_line_size = {{DuckDbCsvRecordLimit.Bytes}},
                quote = {{Literal(configuration.Quote?.ToString() ?? "")}},
                escape = {{Literal(configuration.Escape?.ToString() ?? "")}},
                header = {{(configuration.HasHeader ? "true" : "false")}},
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
