using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal readonly record struct CsvRecordInfo(
    long RecordNumber,
    long FieldCount,
    long ContentLength,
    long LastNonEmptyField,
    string? Terminator,
    bool IsBlank,
    bool IsRepeatedHeader,
    CsvStructuralIssue? Issue,
    bool UsesQuote = false,
    bool UsesEscape = false,
    bool HasAlternativeQuote = false,
    char? AlternativeEscape = null,
    bool HasConflictingDelimiter = false,
    string? AmbiguousRecord = null,
    string? Contents = null,
    long StartOffset = 0
);
