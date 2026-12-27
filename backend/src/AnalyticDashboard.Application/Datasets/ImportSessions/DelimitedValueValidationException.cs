namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class DelimitedValueValidationException(DelimitedValueDiagnostics diagnostics)
    : Exception("Numeric values cannot be converted without loss. Choose a compatible type or VARCHAR.")
{
    public DelimitedValueDiagnostics Diagnostics { get; } = diagnostics;

    public CsvStructuralDiagnostics? Structure { get; set; }
}
