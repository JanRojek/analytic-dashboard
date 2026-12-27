namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record XlsxImportSessionPreviewResult
{
    public sealed record Success(long Revision, XlsxImportPreview Preview)
        : XlsxImportSessionPreviewResult;

    public sealed record NotFound : XlsxImportSessionPreviewResult;

    public sealed record Conflict : XlsxImportSessionPreviewResult;

    public sealed record InvalidColumnNames : XlsxImportSessionPreviewResult;

    public sealed record Failed(XlsxPreviewFailure Failure, string Message)
        : XlsxImportSessionPreviewResult;
}
