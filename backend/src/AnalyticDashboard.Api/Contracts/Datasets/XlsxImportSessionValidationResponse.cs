using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record XlsxImportSessionValidationResponse(
    long Revision,
    XlsxImportPlan Plan,
    XlsxValidationDiagnostics Diagnostics
);
