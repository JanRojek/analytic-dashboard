namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class DiagnosticIndexStorageException(Exception inner)
    : IOException("Diagnostic record storage is unavailable.", inner);
