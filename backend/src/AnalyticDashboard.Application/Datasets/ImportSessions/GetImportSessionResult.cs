using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public abstract record GetImportSessionResult
{
    public sealed record Found(
        ImportSession Session
    ) : GetImportSessionResult;

    public sealed record NotFound : GetImportSessionResult;
}
