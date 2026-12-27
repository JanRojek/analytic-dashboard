using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvValidationSummary(
    int RowCount,
    CsvRepairSummary RepairSummary,
    CsvStructuralDiagnostics Diagnostics,
    string ContentSha256,
    long? RetainedRevision = null
);
