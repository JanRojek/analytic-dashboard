using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvPreviewAlternative(
    CsvFileEncoding Encoding,
    string? Text = null,
    DelimitedTextImportConfiguration? Configuration = null,
    IReadOnlyList<IReadOnlyList<string?>>? Rows = null
);
