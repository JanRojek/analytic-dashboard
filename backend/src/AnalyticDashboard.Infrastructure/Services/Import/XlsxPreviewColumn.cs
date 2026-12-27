using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record XlsxPreviewColumn(
    int Column,
    ImportColumnDefinition Definition,
    XlsxPreviewColumnKind Kind,
    int IssueCellCount,
    bool NumericPrecisionRisk,
    bool HeaderNameChanged
);
