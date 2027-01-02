using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record StructuredEdit(
    IImportPlan Plan,
    long Row,
    DiagnosticCell[] Before,
    string?[] After,
    string SourceSha256
)
{
    internal CsvManualCorrection? UndoneRecord { get; init; }
    internal XlsxManualCorrection? UndoneCell { get; init; }
}

