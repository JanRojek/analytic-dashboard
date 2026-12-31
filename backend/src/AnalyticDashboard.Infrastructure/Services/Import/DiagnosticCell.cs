namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record DiagnosticCell(int Column, string Kind, string? Value, string? SourceKind = null,
    string? OriginalValue = null, string? Interpretation = null, long? WorkingOffset = null,
    long? OriginalOffset = null, int? LexicalLength = null, bool EscapedUtf16 = false,
    bool OriginalEscapedUtf16 = false, bool IsCorrection = false, bool IsExtra = false,
    string? BeforeRepairKind = null, string? BeforeRepairValue = null);
