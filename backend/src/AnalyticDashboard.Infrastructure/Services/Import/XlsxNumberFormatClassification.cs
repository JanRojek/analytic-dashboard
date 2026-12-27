namespace AnalyticDashboard.Infrastructure.Services.Import;

public readonly record struct XlsxNumberFormatClassification(
    XlsxNumberFormatKind Kind,
    XlsxNumberFormatIssue Issue = XlsxNumberFormatIssue.None
);
