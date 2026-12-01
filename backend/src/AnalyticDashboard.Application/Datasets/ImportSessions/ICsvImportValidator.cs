using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface ICsvImportValidator
{
    Task<int> ValidateAsync(
        string sourceStorageKey,
        CsvImportPlan plan,
        CancellationToken cancellationToken
    );
}
