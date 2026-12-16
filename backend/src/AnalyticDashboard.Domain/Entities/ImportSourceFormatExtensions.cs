namespace AnalyticDashboard.Domain.Entities;

public static class ImportSourceFormatExtensions
{
    public static string GetFileExtension(this ImportSourceFormat sourceFormat)
    {
        return sourceFormat switch
        {
            ImportSourceFormat.Csv => ".csv",
            _ => throw new ArgumentOutOfRangeException(nameof(sourceFormat))
        };
    }
}
