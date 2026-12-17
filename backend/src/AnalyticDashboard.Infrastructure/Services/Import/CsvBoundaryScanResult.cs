namespace AnalyticDashboard.Infrastructure.Services.Import;

internal enum CsvBoundaryScanResult
{
    EndOfSource,
    EndOfSample,
    Stopped,
    UncertainBoundary
}
