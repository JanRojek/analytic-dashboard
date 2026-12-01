using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface ICsvImportValidator
{
    Task<int> ValidateAsync(
        string sourceStorageKey,
        CsvImportPlan plan,
        CancellationToken cancellationToken
    );
}

public abstract record ImportSessionValidationResult
{
    public sealed record Success(long Revision, CsvImportPlan Plan)
        : ImportSessionValidationResult;

    public sealed record NotFound : ImportSessionValidationResult;

    public sealed record Conflict : ImportSessionValidationResult;

    public sealed record InvalidTypes : ImportSessionValidationResult;

    public sealed record StructuralFailure(
        long Revision,
        CsvStructuralDiagnostics Diagnostics
    ) : ImportSessionValidationResult;

    public sealed record Failed(CsvPreviewFailure Failure, string Message)
        : ImportSessionValidationResult;
}
