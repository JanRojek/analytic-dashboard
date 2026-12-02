using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record ImportSessionRawPreviewResponse(
    long Revision,
    CsvFileEncoding Encoding,
    string Text,
    bool IsTruncated,
    bool EncodingWasInferred,
    long Offset = 0,
    int SkipLeadingLines = 0
);
