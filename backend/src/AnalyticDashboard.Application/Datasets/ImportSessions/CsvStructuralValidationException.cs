namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class CsvStructuralValidationException : Exception
{
    public CsvStructuralDiagnostics Diagnostics { get; }

    public CsvStructuralValidationException(
        CsvStructuralDiagnostics diagnostics)
        : base("CSV structural issues must be resolved before import.")
    {
        Diagnostics = diagnostics;
    }
}
