using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvImportPreview(
    CsvImportConfiguration Configuration,
    IReadOnlyList<CsvPreviewColumn> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    bool HasTruncatedValues,
    bool EncodingWasInferred,
    bool IsSchemaOnly = false
);
