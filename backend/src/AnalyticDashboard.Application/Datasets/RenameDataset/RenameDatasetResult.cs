namespace AnalyticDashboard.Application.Datasets.RenameDataset;

public abstract record RenameDatasetResult
{
    public sealed record Success : RenameDatasetResult;

    public sealed record NotFound : RenameDatasetResult;

    public sealed record InvalidName(string Message) : RenameDatasetResult;
}
