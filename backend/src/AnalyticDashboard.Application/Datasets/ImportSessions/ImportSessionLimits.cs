namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public static class ImportSessionLimits
{
    public const long MaxCsvFileBytes = 1024L * 1024 * 1024;

    public const long MaxCsvRequestBytes = MaxCsvFileBytes + 1024 * 1024;
}
