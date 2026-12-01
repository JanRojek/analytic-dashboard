namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class CsvPreviewException : Exception
{
    public CsvPreviewFailure Failure { get; }

    public CsvPreviewException(CsvPreviewFailure failure, string message)
        : base(message)
    {
        Failure = failure;
    }
}
