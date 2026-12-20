namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class CsvStructuralValidationException : Exception
{
    public CsvStructuralDiagnostics Diagnostics { get; }

    public CsvStructuralValidationException(
        CsvStructuralDiagnostics diagnostics)
        : base("Structural issues must be resolved before import.")
    {
        Diagnostics = diagnostics;
    }
}
