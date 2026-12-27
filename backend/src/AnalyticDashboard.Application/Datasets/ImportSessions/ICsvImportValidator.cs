using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface ICsvImportValidator
{
    Task<CsvValidationSummary> ValidateSessionAsync(
        ImportSession session,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken
    );

    Task<CsvValidationSummary> ValidateAsync(
        string sourceStorageKey,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken
    );
}
