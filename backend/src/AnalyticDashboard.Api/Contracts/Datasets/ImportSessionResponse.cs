using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionResponse(
    Guid Id,
    string OriginalFileName,
    long FileSizeBytes,
    ImportSessionStatus Status,
    long Revision,
    CsvImportConfiguration? Configuration,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    Guid? ConfirmedImportJobId,
    CsvImportPlan? Plan = null
)
{
    public static ImportSessionResponse FromSession(ImportSession session)
    {
        return new ImportSessionResponse(
            session.Id,
            session.OriginalFileName,
            session.FileSizeBytes,
            session.Status,
            session.Revision,
            session.Configuration,
            session.CreatedAtUtc,
            session.ExpiresAtUtc,
            session.ConfirmedImportJobId,
            session.Plan
        );
    }
}
