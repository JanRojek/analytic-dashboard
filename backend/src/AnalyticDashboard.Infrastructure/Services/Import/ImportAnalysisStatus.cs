namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record ImportAnalysisStatus(Guid AnalysisId, long BaseRevision, long? ValidatedRevision,
    string? SettingsKey, string State, bool ScanComplete, bool IndexComplete, long IndexBytes,
    DiagnosticGroup[] Groups, string? Failure, long? LastCertifiedRow, long? BoundaryOffset);
