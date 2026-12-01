namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class CsvPreviewException : Exception
{
    public CsvPreviewFailure Failure { get; }

    public CsvStructuralDiagnostics? Diagnostics { get; }

    public CsvPreviewException(
        CsvPreviewFailure failure,
        string message,
        CsvStructuralDiagnostics? diagnostics = null)
        : base(message)
    {
        Failure = failure;
        Diagnostics = diagnostics;
    }
}
