namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record XlsxImportSessionDiscoveryResult<T>
{
    public sealed record Success(long Revision, T Value) : XlsxImportSessionDiscoveryResult<T>;

    public sealed record NotFound : XlsxImportSessionDiscoveryResult<T>;

    public sealed record Conflict : XlsxImportSessionDiscoveryResult<T>;

    public sealed record Failed(XlsxPreviewFailure Failure, string Message) : XlsxImportSessionDiscoveryResult<T>;
}
