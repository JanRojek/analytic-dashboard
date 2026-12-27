namespace AnalyticDashboard.Infrastructure.Services.Import;

public readonly record struct XlsxTemporalConversionResult(
    XlsxNumberFormatKind Kind,
    string RawValue,
    string? CandidateValue,
    XlsxTemporalConversionIssue Issue,
    string? OriginalUtcOffset = null
);
