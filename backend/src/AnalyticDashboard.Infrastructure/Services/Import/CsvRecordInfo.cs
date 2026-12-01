using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal readonly record struct CsvRecordInfo(
    long RecordNumber,
    long FieldCount,
    long ContentLength,
    long LastNonEmptyField,
    char? Terminator,
    bool IsBlank,
    bool IsRepeatedHeader,
    CsvStructuralIssue? Issue
);
