using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionValidationResponse(
    long Revision,
    CsvImportPlan Plan,
    CsvStructuralDiagnosticsResponse? Diagnostics = null
);
