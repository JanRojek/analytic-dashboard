using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public interface IXlsxImportValidator
{
    Task<XlsxValidationSummary> ValidateAsync(
        string sourceStorageKey,
        XlsxImportPlan plan,
        CancellationToken cancellationToken);
}
