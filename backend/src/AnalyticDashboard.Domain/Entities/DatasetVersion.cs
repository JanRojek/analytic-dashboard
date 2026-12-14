namespace AnalyticDashboard.Domain.Entities;

public sealed class DatasetVersion
{
    public const int MaxOriginalFileNameLength = 255;

    public Guid Id { get; private set; }

    public ImportSourceFormat SourceFormat { get; private set; }

    public Guid DatasetId { get; private set; }

    public int VersionNumber { get; private set; }

    public string OriginalFileName { get; private set; }

    public string? StorageKey { get; private set; }

    public DatasetVersionStatus Status { get; private set; }

    public int? RowCount { get; private set; }

    public int? ColumnCount { get; private set; }

    public int? QualityIssueCount { get; private set; }

    public long? SourceFileSizeBytes { get; private set; }

    public long? ParquetFileSizeBytes { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DatasetVersion(
        Guid datasetId,
        int versionNumber,
        ImportSourceFormat sourceFormat,
        string originalFileName,
        long? sourceFileSizeBytes = null)
        : this(
            Guid.NewGuid(),
            datasetId,
            versionNumber,
            sourceFormat,
            originalFileName,
            sourceFileSizeBytes
        ) { }

    public DatasetVersion(
        Guid id,
        Guid datasetId,
        int versionNumber,
        ImportSourceFormat sourceFormat,
        string originalFileName,
        long? sourceFileSizeBytes = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Dataset version id cannot be empty.", nameof(id));
        }

        if (datasetId == Guid.Empty)
        {
            throw new ArgumentException(
                "DatasetId cannot be empty."
            );
        }

        if (versionNumber < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(versionNumber),
                "Version number must be greater than zero."
            );
        }

        if (!Enum.IsDefined(sourceFormat))
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFormat));
        }

        if (string.IsNullOrWhiteSpace(originalFileName))
        {
            throw new ArgumentException(
                "Original file name cannot be empty."
            );
        }

        Id = id;
        DatasetId = datasetId;
        VersionNumber = versionNumber;
        SourceFormat = sourceFormat;
        OriginalFileName = originalFileName;
        if (sourceFileSizeBytes is { } sourceSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceSize, nameof(sourceFileSizeBytes));
        }

        SourceFileSizeBytes = sourceFileSizeBytes;
        Status = DatasetVersionStatus.Pending;
        CreatedAtUtc = DateTime.UtcNow;
    }

    public void MarkReady(
        string storageKey,
        int rowCount,
        int columnCount,
        int? qualityIssueCount = null,
        long? parquetFileSizeBytes = null)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw new ArgumentException(
                "Storage key cannot be empty."
            );
        }

        if (rowCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rowCount)
            );
        }

        if (columnCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(columnCount)
            );
        }

        ArgumentOutOfRangeException.ThrowIfNegative(
            qualityIssueCount.GetValueOrDefault(),
            nameof(qualityIssueCount)
        );

        if (Status != DatasetVersionStatus.Pending)
        {
            throw new InvalidOperationException(
                "Only a pending dataset version can become ready."
            );
        }

        if (parquetFileSizeBytes is { } parquetSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(parquetSize, nameof(parquetFileSizeBytes));
        }

        StorageKey = storageKey;
        RowCount = rowCount;
        ColumnCount = columnCount;
        QualityIssueCount = qualityIssueCount;
        ParquetFileSizeBytes = parquetFileSizeBytes;
        Status = DatasetVersionStatus.Ready;
    }

    public void MarkFailed()
    {
        if (Status != DatasetVersionStatus.Pending)
        {
            throw new InvalidOperationException(
                "Only a pending dataset version can fail."
            );
        }

        Status = DatasetVersionStatus.Failed;
    }
}
