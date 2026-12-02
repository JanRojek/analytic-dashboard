using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record GetImportSessionRawPreviewQuery(
    Guid SessionId,
    Guid ProjectId,
    Guid OwnerId,
    CsvFileEncoding? Encoding,
    long Offset = 0,
    int SkipLeadingLines = 0
);
