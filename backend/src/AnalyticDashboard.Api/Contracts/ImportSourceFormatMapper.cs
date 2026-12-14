using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts;

public static class ImportSourceFormatMapper
{
    public static string? ToResponseValue(ImportSourceFormat? sourceFormat)
    {
        return sourceFormat switch
        {
            ImportSourceFormat.Csv => "CSV",
            null => null,
            _ => throw new ArgumentOutOfRangeException()
        };
    }
}
