using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface ICsvImportValidator
{
    Task<CsvValidationSummary> ValidateAsync(
        string sourceStorageKey,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken
    );
}
