namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public static class ImportSessionLimits
{
    public const long MaxDelimitedTextFileBytes = 1024L * 1024 * 1024;

    public const long MaxDelimitedTextRequestBytes = MaxDelimitedTextFileBytes + 1024 * 1024;
}
