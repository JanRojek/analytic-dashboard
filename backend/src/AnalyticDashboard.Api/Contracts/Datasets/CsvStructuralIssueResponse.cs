using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record CsvStructuralIssueResponse(
    CsvStructuralIssueKind Kind,
    long? RecordNumber,
    bool IsHeader,
    long? ActualFieldCount,
    string? RawRecord = null,
    bool RawRecordTruncated = false
);
