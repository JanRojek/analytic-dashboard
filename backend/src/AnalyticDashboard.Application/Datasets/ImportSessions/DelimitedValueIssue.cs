namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record DelimitedValueIssue(
    long RecordNumber,
    int Column,
    string ColumnName,
    string TargetType,
    string Kind,
    string SourceValue,
    bool IsTruncated,
    bool IsPreparedRecord = false
);
