namespace AnalyticDashboard.Infrastructure.Services.Import;

internal readonly record struct CsvUtf8Source(string Path, bool HasGeneratedPreamble = false);
