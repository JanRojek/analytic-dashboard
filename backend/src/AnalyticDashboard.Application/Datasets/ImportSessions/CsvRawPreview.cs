using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvRawPreview(
    CsvFileEncoding Encoding,
    string Text,
    bool IsTruncated,
    bool EncodingWasInferred,
    long Offset = 0,
    int SkipLeadingLines = 0
);
