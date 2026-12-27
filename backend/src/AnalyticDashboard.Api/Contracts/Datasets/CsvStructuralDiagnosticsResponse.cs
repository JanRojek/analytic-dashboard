using AnalyticDashboard.Application.Datasets.ImportSessions;

namespace AnalyticDashboard.Api.Contracts.Datasets;

public sealed record CsvStructuralDiagnosticsResponse(
    int ExpectedFieldCount,
    bool HasHeader,
    long CompletedRecordCount,
    long MissingFieldRecordCount,
    long ExtraFieldRecordCount,
    long BlankRecordCount,
    bool IsComplete,
    bool HasUncertainRecordBoundaries,
    bool IssuesTruncated,
    IReadOnlyList<CsvStructuralIssueResponse> Issues,
    bool HeaderHasIssues,
    long MissingDataRecordCount,
    long MissingDataFieldCount,
    long TrimmableExtraFieldRecordCount,
    long TrimmableExtraFieldCount,
    long BlankDataRecordCount,
    long RepeatedHeaderRecordCount,
    bool RepeatedHeaderDetectionLimited,
    long AffectedCompletedRecordCount,
    bool HasIssues,
    IReadOnlyList<CsvStructuralIssueResponse>? UnresolvedIssues = null,
    long? UnresolvedIssueCount = null
)
{
    public static CsvStructuralDiagnosticsResponse FromDiagnostics(CsvStructuralDiagnostics diagnostics)
    {
        return new CsvStructuralDiagnosticsResponse(
            diagnostics.ExpectedFieldCount,
            diagnostics.HasHeader,
            diagnostics.CompletedRecordCount,
            diagnostics.MissingFieldRecordCount,
            diagnostics.ExtraFieldRecordCount,
            diagnostics.BlankRecordCount,
            diagnostics.IsComplete,
            diagnostics.HasUncertainRecordBoundaries,
            diagnostics.IssuesTruncated,
            diagnostics.Issues.Select(issue => new CsvStructuralIssueResponse(
                issue.Kind,
                issue.RecordNumber,
                issue.IsHeader,
                issue.ActualFieldCount,
                issue.RawRecord,
                issue.RawRecordTruncated,
                issue.RawRecordStartOffset,
                issue.ErrorOffset,
                issue.OriginalRawRecordStartOffset,
                issue.OriginalErrorOffset,
                issue.IsPreparedRecord
            )).ToArray(),
            diagnostics.HeaderHasIssues,
            diagnostics.MissingDataRecordCount,
            diagnostics.MissingDataFieldCount,
            diagnostics.TrimmableExtraFieldRecordCount,
            diagnostics.TrimmableExtraFieldCount,
            diagnostics.BlankDataRecordCount,
            diagnostics.RepeatedHeaderRecordCount,
            diagnostics.RepeatedHeaderDetectionLimited,
            diagnostics.AffectedCompletedRecordCount,
            diagnostics.HasIssues,
            diagnostics.UnresolvedIssues?.Select(issue => new CsvStructuralIssueResponse(
                issue.Kind,
                issue.RecordNumber,
                issue.IsHeader,
                issue.ActualFieldCount,
                issue.RawRecord,
                issue.RawRecordTruncated,
                issue.RawRecordStartOffset,
                issue.ErrorOffset,
                issue.OriginalRawRecordStartOffset,
                issue.OriginalErrorOffset,
                issue.IsPreparedRecord
            )).ToArray(),
            diagnostics.UnresolvedIssueCount
        );
    }
}
