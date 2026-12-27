using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionValidationRequest(
    long? ExpectedRevision,
    IReadOnlyList<string>? ColumnTypes,
    CsvRepairOptions? RepairOptions = null,
    IReadOnlyList<CsvManualCorrectionRequest?>? ManualCorrections = null,
    IReadOnlyList<CsvFragmentCorrectionRequest?>? FragmentCorrections = null,
    IReadOnlyList<string?>? DateFormats = null
);
