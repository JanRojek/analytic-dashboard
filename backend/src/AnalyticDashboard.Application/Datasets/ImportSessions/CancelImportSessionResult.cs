namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record CancelImportSessionResult
{
    public sealed record Cancelled : CancelImportSessionResult;

    public sealed record NotFound : CancelImportSessionResult;

    public sealed record AlreadyConfirmed : CancelImportSessionResult;
}
