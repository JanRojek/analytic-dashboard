namespace AnalyticDashboard.Application.Analytics.QueryDataset;

public abstract record DatasetQueryReadResult
{
    public sealed record Success(
        IReadOnlyList<Row> Rows
    ) : DatasetQueryReadResult;

    public sealed record InvalidQuery(
        string Message
    ) : DatasetQueryReadResult;

    public sealed record Row(
        string? Label,
        double Value,
        string? ExactValue = null,
        bool IsApproximate = false
    );
}
