using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal readonly record struct XlsxValueConversionResult(
    string? Value,
    XlsxValidationIssueKind? Issue = null,
    bool UsesRawFormattedText = false
)
{
    public static XlsxValueConversionResult Failure(XlsxValidationIssueKind issue)
    {
        return new XlsxValueConversionResult(null, issue);
    }
}
