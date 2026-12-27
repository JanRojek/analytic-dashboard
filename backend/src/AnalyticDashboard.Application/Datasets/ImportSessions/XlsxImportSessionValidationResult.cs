using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record XlsxImportSessionValidationResult
{
    public sealed record Success(
        long Revision,
        XlsxImportPlan Plan,
        XlsxValidationDiagnostics Diagnostics
    ) : XlsxImportSessionValidationResult;

    public sealed record NotFound : XlsxImportSessionValidationResult;

    public sealed record Conflict : XlsxImportSessionValidationResult;

    public sealed record InvalidTypes : XlsxImportSessionValidationResult;

    public sealed record InvalidManualCorrections : XlsxImportSessionValidationResult;

    public sealed record InvalidCells(
        long Revision,
        IReadOnlyList<ImportColumnDefinition> Columns,
        XlsxValidationDiagnostics Diagnostics
    ) : XlsxImportSessionValidationResult;

    public sealed record Failed(XlsxPreviewFailure Failure, string Message)
        : XlsxImportSessionValidationResult;
}
