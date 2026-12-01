using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record CreateImportSessionResult
{
    public sealed record Created(ImportSession Session) : CreateImportSessionResult;

    public sealed record ProjectNotFound : CreateImportSessionResult;

    public sealed record LimitReached : CreateImportSessionResult;

    public sealed record InvalidFile(string Message) : CreateImportSessionResult;

    public sealed record SessionUnavailable : CreateImportSessionResult;
}

public enum CancelImportSessionResult
{
    Cancelled,
    NotFound,
    AlreadyConfirmed
}
