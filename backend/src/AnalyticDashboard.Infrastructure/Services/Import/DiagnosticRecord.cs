namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record DiagnosticRecord(long Row, int FirstColumn, int Width, long? ActualFields,
    DiagnosticIssue[] Issues, string? Raw = null, string? Prepared = null, long? WorkingOffset = null,
    long? OriginalOffset = null, string? Sheet = null, DiagnosticCell[]? Cells = null,
    bool ReliableFields = true, char? Delimiter = null, char? Quote = null, char? Escape = null,
    bool Replaced = false, bool RawTruncated = false, long? RowAfterApprovedSkips = null,
    long? ErrorOffset = null, long? OriginalErrorOffset = null,
    long? RawFieldCount = null);
