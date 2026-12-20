namespace AnalyticDashboard.Domain.Entities;

public static class ImportSourceFormatExtensions
{
    public static bool IsDelimitedText(this ImportSourceFormat sourceFormat) =>
        sourceFormat is ImportSourceFormat.Csv or ImportSourceFormat.Tsv;

    public static string GetFileExtension(this ImportSourceFormat sourceFormat)
    {
        return sourceFormat switch
        {
            ImportSourceFormat.Csv => ".csv",
            ImportSourceFormat.Tsv => ".tsv",
            _ => throw new ArgumentOutOfRangeException(nameof(sourceFormat))
        };
    }
}
