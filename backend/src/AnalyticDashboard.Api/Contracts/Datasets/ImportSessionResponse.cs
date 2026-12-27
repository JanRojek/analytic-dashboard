using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionResponse(
    Guid Id,
    string OriginalFileName,
    string SourceFormat,
    long FileSizeBytes,
    ImportSessionStatus Status,
    long Revision,
    object? Configuration,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    Guid? ConfirmedImportJobId,
    object? Plan = null
)
{
    public static ImportSessionResponse FromSession(ImportSession session)
    {
        return new ImportSessionResponse(
            session.Id,
            session.OriginalFileName,
            ImportSourceFormatMapper.ToResponseValue(session.SourceFormat),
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
