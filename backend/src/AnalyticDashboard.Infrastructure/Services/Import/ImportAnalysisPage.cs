namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record ImportAnalysisPage(Guid AnalysisId, string Code, long Occurrences, long AffectedRecords,
    long AvailableRecords, bool ScanComplete, bool IndexComplete, long[] Rows, int? NextStart);
