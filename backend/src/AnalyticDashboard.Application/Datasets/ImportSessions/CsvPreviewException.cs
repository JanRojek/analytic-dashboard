namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class CsvPreviewException : Exception
{
    public CsvPreviewFailure Failure { get; }

    public CsvStructuralDiagnostics? Diagnostics { get; }

    public IReadOnlyList<CsvPreviewAlternative>? Alternatives { get; }

    public CsvPreviewException(
        CsvPreviewFailure failure,
        string message,
        CsvStructuralDiagnostics? diagnostics = null,
        IReadOnlyList<CsvPreviewAlternative>? alternatives = null)
        : base(message)
    {
        Failure = failure;
        Diagnostics = diagnostics;
        Alternatives = alternatives;
    }
}
