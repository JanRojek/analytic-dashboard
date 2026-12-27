using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record ImportSessionValidationResult
{
    public sealed record Success(
        long Revision,
        DelimitedTextImportPlan Plan,
        CsvStructuralDiagnostics Diagnostics
    ) : ImportSessionValidationResult;

    public sealed record NotFound : ImportSessionValidationResult;

    public sealed record Conflict : ImportSessionValidationResult;

    public sealed record InvalidTypes : ImportSessionValidationResult;

    public sealed record InvalidRepairOptions : ImportSessionValidationResult;

    public sealed record InvalidManualCorrections : ImportSessionValidationResult;

    public sealed record InvalidFragmentCorrections : ImportSessionValidationResult;

    public sealed record ValueFailure(
        long Revision,
        DelimitedValueDiagnostics Diagnostics,
        CsvStructuralDiagnostics? Structure
    ) : ImportSessionValidationResult;

    public sealed record StructuralFailure(
        long Revision,
        CsvStructuralDiagnostics Diagnostics
    ) : ImportSessionValidationResult;

    public sealed record Failed(
        CsvPreviewFailure Failure,
        string Message,
        CsvStructuralDiagnostics? Diagnostics = null
    ) : ImportSessionValidationResult;
}
