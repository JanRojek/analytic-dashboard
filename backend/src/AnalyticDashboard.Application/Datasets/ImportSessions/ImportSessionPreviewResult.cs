namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record ImportSessionPreviewResult
{
    public sealed record Success(long Revision, CsvImportPreview Preview)
        : ImportSessionPreviewResult;

    public sealed record NotFound : ImportSessionPreviewResult;

    public sealed record Conflict : ImportSessionPreviewResult;

    public sealed record Failed(
        CsvPreviewFailure Failure,
        string Message,
        IReadOnlyList<CsvPreviewAlternative>? Alternatives = null)
        : ImportSessionPreviewResult;
}
