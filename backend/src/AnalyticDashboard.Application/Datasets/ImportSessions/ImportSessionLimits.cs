using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public static class ImportSessionLimits
{
    public const long MaxDelimitedTextFileBytes = 1024L * 1024 * 1024;

    public const long MaxDelimitedTextRequestBytes = MaxDelimitedTextFileBytes + 1024 * 1024;

    public const long MaxXlsxFileBytes = 128L * 1024 * 1024;

    public const long MaxXlsxRequestBytes = MaxXlsxFileBytes + 1024 * 1024;

    public static (long FileBytes, long RequestBytes, string DisplaySize) ForFormat(
        ImportSourceFormat sourceFormat)
    {
        return sourceFormat switch
        {
            ImportSourceFormat.Csv or ImportSourceFormat.Tsv =>
                (MaxDelimitedTextFileBytes, MaxDelimitedTextRequestBytes, "1 GiB"),

            ImportSourceFormat.Xlsx =>
                (MaxXlsxFileBytes, MaxXlsxRequestBytes, "128 MiB"),

            _ => throw new ArgumentOutOfRangeException(nameof(sourceFormat))
        };
    }
}
