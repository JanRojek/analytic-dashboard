using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionResponse(
    Guid Id,
    string OriginalFileName,
    string SourceFormat,
    long FileSizeBytes,
    ImportSessionStatus Status,
    long Revision,
    DelimitedTextImportConfiguration? Configuration,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    Guid? ConfirmedImportJobId,
    DelimitedTextImportPlan? Plan = null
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
            (DelimitedTextImportConfiguration?)session.Configuration,
            session.CreatedAtUtc,
            session.ExpiresAtUtc,
            session.ConfirmedImportJobId,
            (DelimitedTextImportPlan?)session.Plan
        );
    }
}
