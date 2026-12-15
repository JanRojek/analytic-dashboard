using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionPreviewResponse(
    long Revision,
    DelimitedTextImportConfiguration Configuration,
    IReadOnlyList<CsvPreviewColumnResponse> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    bool HasTruncatedValues,
    bool EncodingWasInferred,
    bool IsSchemaOnly = false
);
