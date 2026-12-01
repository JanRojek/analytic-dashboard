namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public enum CsvStructuralIssueKind
{
    MissingFields,
    ExtraFields,
    BlankRecord,
    InvalidEscape,
    UnexpectedCharacterAfterQuote,
    UnexpectedQuote,
    UnclosedQuote,
    NoRecords
}
