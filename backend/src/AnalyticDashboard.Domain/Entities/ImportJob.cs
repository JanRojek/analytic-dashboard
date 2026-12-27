using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Domain.Entities;

public sealed class ImportJob
{
    public Guid Id { get; private set; }

    public ImportSourceFormat SourceFormat { get; private set; }

    public Guid DatasetVersionId { get; private set; }

    public string SourceFileName { get; private set; }

    public string SourceStorageKey { get; private set; }

    public IImportPlan? Plan { get; private set; }

    public bool RequiresValidatedArtifact { get; private set; }

    public ImportJobStatus Status { get; private set; }

    public long AttemptNumber { get; private set; }

    public DateTime? LeaseExpiresAtUtc { get; private set; }

    public string? ErrorMessage { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? StartedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    private ImportJob(
        ImportSourceFormat sourceFormat,
        Guid datasetVersionId,
        string sourceFileName,
        string sourceStorageKey)
    {
        if (datasetVersionId == Guid.Empty)
        {
            throw new ArgumentException(
                "DatasetVersionId cannot be empty."
            );
        }

        if (string.IsNullOrWhiteSpace(sourceFileName))
        {
            throw new ArgumentException(
                "Source file name cannot be empty."
            );
        }

        if (string.IsNullOrWhiteSpace(sourceStorageKey))
        {
            throw new ArgumentException(
                "Source storage key cannot be empty."
            );
        }

        Id = Guid.NewGuid();
        SourceFormat = sourceFormat;
        DatasetVersionId = datasetVersionId;
        SourceFileName = sourceFileName;
        SourceStorageKey = sourceStorageKey;
        Status = ImportJobStatus.Pending;
        CreatedAtUtc = DateTime.UtcNow;
    }

    public static ImportJob CreateValidated(
        ImportSourceFormat sourceFormat,
        Guid datasetVersionId,
        string sourceFileName,
        string sourceStorageKey,
        IImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!Enum.IsDefined(sourceFormat))
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFormat));
        }

        if (plan.ValidatedRowCount is null || !ImportColumnSchema.HasSupportedTypes(plan.Columns))
        {
            throw new ArgumentException("The import plan must be validated.", nameof(plan));
        }

        if (!plan.Configuration.SupportsSourceFormat(sourceFormat))
        {
            throw new ArgumentException("The import plan does not support the source format.", nameof(plan));
        }

        return new ImportJob(sourceFormat, datasetVersionId, sourceFileName, sourceStorageKey)
        {
            Plan = plan
        };
    }

    internal void RequireValidatedArtifact()
    {
        RequiresValidatedArtifact = true;
    }

    public void MarkCompleted()
    {
        if (Status != ImportJobStatus.Running)
        {
            throw new InvalidOperationException(
                "Only a running import job can complete."
            );
        }

        Status = ImportJobStatus.Completed;
        LeaseExpiresAtUtc = null;
        CompletedAtUtc = DateTime.UtcNow;
    }

    public void MarkFailed(
        string errorMessage)
    {
        if (Status is not (
            ImportJobStatus.Pending
            or ImportJobStatus.Running))
        {
            throw new InvalidOperationException(
                "Only a pending or running import job can fail."
            );
        }

        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            throw new ArgumentException(
                "Error message cannot be empty."
            );
        }

        Status = ImportJobStatus.Failed;
        LeaseExpiresAtUtc = null;
        ErrorMessage = errorMessage.Trim();
        CompletedAtUtc = DateTime.UtcNow;
    }
}
