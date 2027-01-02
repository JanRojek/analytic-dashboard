namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class ImportAnalysisContext
{
    internal ImportDiagnosticIndex? Index { get; set; }
    public string? SourceSha256 => Index?.SourceSha256;
    public StructuredEdit? Undo { get; set; }
    public DiagnosticCell[]? RecoveredBefore { get; internal set; }
}
