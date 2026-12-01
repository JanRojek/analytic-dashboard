using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed record CsvPreviewColumn(
    string Name,
    string SuggestedType,
    string ImportType
);

public sealed record CsvImportPreview(
    CsvImportConfiguration Configuration,
    IReadOnlyList<CsvPreviewColumn> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    bool HasTruncatedValues,
    bool EncodingWasInferred
);

public interface ICsvImportPreviewReader
{
    Task<CsvImportPreview> ReadAsync(
        string sourceStorageKey,
        CsvImportConfiguration? configuration,
        CancellationToken cancellationToken
    );
}

public enum CsvPreviewFailure
{
    InvalidCsv,
    SourceUnavailable,
    Busy,
    Timeout,
    UnsupportedEncoding,
    TooManyColumns
}

public sealed class CsvPreviewException : Exception
{
    public CsvPreviewFailure Failure { get; }

    public CsvPreviewException(CsvPreviewFailure failure, string message)
        : base(message)
    {
        Failure = failure;
    }
}
