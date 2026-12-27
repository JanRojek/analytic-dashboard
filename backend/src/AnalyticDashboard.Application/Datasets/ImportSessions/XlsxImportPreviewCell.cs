namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record XlsxImportPreviewCell(
    string SourceKind,
    string? RawValue,
    string? CandidateValue,
    bool HasFormula,
    string? NumberFormatKind,
    string? NumberFormatIssue,
    string? TemporalKind,
    string? TemporalIssue,
    string? OriginalUtcOffset,
    bool HasIssue,
    bool HasInvalidText,
    bool HasEscapedInvalidUnicode,
    bool IsTruncated
);
