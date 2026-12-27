namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class XlsxPreviewException : Exception
{
    public XlsxPreviewFailure Failure { get; }

    public XlsxPreviewException(XlsxPreviewFailure failure, string message)
        : base(message)
    {
        Failure = failure;
    }
}
