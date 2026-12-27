using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts;

public static class ImportSourceFormatMapper
{
    public static string? ToResponseValue(ImportSourceFormat? sourceFormat) =>
        sourceFormat is { } format ? ToResponseValue(format) : null;

    public static string ToResponseValue(ImportSourceFormat sourceFormat)
    {
        return sourceFormat switch
        {
            ImportSourceFormat.Csv => "CSV",
            ImportSourceFormat.Tsv => "TSV",
            ImportSourceFormat.Xlsx => "XLSX",
            _ => throw new ArgumentOutOfRangeException(nameof(sourceFormat))
        };
    }
}
