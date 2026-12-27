namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record GetImportSessionRawPreviewResult
{
    public sealed record Success(long Revision, CsvRawPreview Preview)
        : GetImportSessionRawPreviewResult;

    public sealed record NotFound : GetImportSessionRawPreviewResult;

    public sealed record Conflict : GetImportSessionRawPreviewResult;

    public sealed record Failed(
        CsvPreviewFailure Failure,
        string Message,
        IReadOnlyList<CsvPreviewAlternative>? Alternatives = null)
        : GetImportSessionRawPreviewResult;
}
