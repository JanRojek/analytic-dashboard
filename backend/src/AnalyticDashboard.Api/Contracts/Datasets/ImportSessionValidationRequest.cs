using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionValidationRequest(
    long? ExpectedRevision,
    IReadOnlyList<string>? ColumnTypes
);

public sealed record ConfirmImportSessionRequest(
    long? ExpectedRevision,
    string? DatasetName
);

public sealed record ImportSessionValidationResponse(
    long Revision,
    CsvImportPlan Plan
);
