using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public interface IValidatedArtifactExecutor
{
    Task<ImportArtifact> VerifyValidatedArtifactAsync(
        ValidatedImportArtifact artifact,
        IImportPlan plan,
        CancellationToken cancellationToken
    );
}
