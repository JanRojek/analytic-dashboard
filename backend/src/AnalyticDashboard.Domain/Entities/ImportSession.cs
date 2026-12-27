using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Domain.Entities;

public sealed class ImportSession
{
    public Guid Id { get; private set; }

    public Guid OwnerId { get; private set; }

    public ImportSourceFormat SourceFormat { get; private set; }

    public Guid DatasetId { get; private set; }

    public Guid DatasetVersionId { get; private set; }

    public string OriginalFileName { get; private set; } = null!;

    public long FileSizeBytes { get; private set; }

    public string SourceStorageKey { get; private set; } = null!;

    public ImportSessionStatus Status { get; private set; }

    public long Revision { get; private set; }

    public IImportConfiguration? Configuration { get; private set; }

    public IImportPlan? Plan { get; private set; }

    public bool RequiresValidatedArtifact { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime ExpiresAtUtc { get; private set; }

    public Guid? ConfirmedImportJobId { get; private set; }

    private ImportSession() {}

    public ImportSession(
        Guid ownerId,
        ImportSourceFormat sourceFormat,
        string originalFileName,
        long fileSizeBytes,
        DateTime nowUtc,
        TimeSpan lifetime)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("OwnerId cannot be empty.", nameof(ownerId));
        }

        if (!Enum.IsDefined(sourceFormat))
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFormat));
        }

        var extension = sourceFormat.GetFileExtension();

        if (string.IsNullOrWhiteSpace(originalFileName)
            || originalFileName.EnumerateRunes().Count() > DatasetVersion.MaxOriginalFileNameLength
            || originalFileName.IndexOfAny(['/', '\\', '\0']) >= 0
            || !string.Equals(Path.GetExtension(originalFileName), extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The original file name does not match the source format.",
                nameof(originalFileName)
            );
        }

        if (fileSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fileSizeBytes));
        }

        RequireUtc(nowUtc);

        if (lifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }

        Id = Guid.NewGuid();
        OwnerId = ownerId;
        SourceFormat = sourceFormat;
        DatasetId = Guid.NewGuid();
        DatasetVersionId = Guid.NewGuid();
        OriginalFileName = originalFileName;
        FileSizeBytes = fileSizeBytes;
        SourceStorageKey = $"datasets/{DatasetId:N}/imports/{DatasetVersionId:N}/source{extension}";
        Status = ImportSessionStatus.Uploading;
        CreatedAtUtc = nowUtc;
        ExpiresAtUtc = nowUtc.Add(lifetime);
    }

    public bool IsExpired(DateTime nowUtc)
    {
        RequireUtc(nowUtc);
        return nowUtc >= ExpiresAtUtc;
    }

    public void MarkReady(DateTime nowUtc)
    {
        EnsureActive(nowUtc, ImportSessionStatus.Uploading);
        AdvanceRevision();
        Status = ImportSessionStatus.Ready;
    }

    public void SetConfiguration(IImportConfiguration configuration, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        EnsureActive(nowUtc, ImportSessionStatus.Ready);
        if (!configuration.SupportsSourceFormat(SourceFormat))
        {
            throw new ArgumentException("Configuration does not support the source format.");
        }
        AdvanceRevision();
        Configuration = configuration;
        Plan = null;
        RequiresValidatedArtifact = false;
    }

    public void SetPreview(IImportPlan plan, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.ValidatedRowCount is not null)
        {
            throw new ArgumentException("A preview cannot contain validation evidence.", nameof(plan));
        }

        ImportColumnSchema.Validate(plan.Columns);
        SetConfiguration(plan.Configuration, nowUtc);
        Plan = plan;
    }

    public void SetValidatedPlan(IImportPlan plan, DateTime nowUtc)
    {
        SetValidatedPlan(plan, nowUtc, requiresArtifact: false);
    }

    internal void SetValidatedPlanWithArtifact(DelimitedTextImportPlan plan, DateTime nowUtc)
    {
        SetValidatedPlan(plan, nowUtc, requiresArtifact: true);
    }

    private void SetValidatedPlan(IImportPlan plan, DateTime nowUtc, bool requiresArtifact)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnsureActive(nowUtc, ImportSessionStatus.Ready);

        if (Plan is null || !plan.Configuration.SupportsSourceFormat(SourceFormat)
            || !plan.Configuration.Equals(Configuration) || plan.ValidatedRowCount is null
            || !Plan.HasSameColumnNamesAs(plan)
            || !ImportColumnSchema.HasSupportedTypes(plan.Columns))
        {
            throw new InvalidOperationException("Validation must match the current preview schema.");
        }

        AdvanceRevision();
        Plan = plan;
        RequiresValidatedArtifact = requiresArtifact;
    }

    public void MarkConfirmed(Guid importJobId, DateTime nowUtc)
    {
        if (RequiresValidatedArtifact)
        {
            throw new InvalidOperationException("The validated artifact must be assigned during confirmation.");
        }

        Confirm(importJobId, nowUtc);
    }

    internal void ConfirmWithArtifact(Guid importJobId, DateTime nowUtc)
    {
        Confirm(importJobId, nowUtc);
        RequiresValidatedArtifact = false;
    }

    private void Confirm(Guid importJobId, DateTime nowUtc)
    {
        EnsureActive(nowUtc, ImportSessionStatus.Ready);

        if (importJobId == Guid.Empty || Plan?.ValidatedRowCount is null
            || !ImportColumnSchema.HasSupportedTypes(Plan.Columns))
        {
            throw new InvalidOperationException("A validated import plan and job id are required.");
        }

        AdvanceRevision();
        ConfirmedImportJobId = importJobId;
        Status = ImportSessionStatus.Confirmed;
    }

    private void EnsureActive(DateTime nowUtc, ImportSessionStatus expectedStatus)
    {
        if (Status != expectedStatus)
        {
            throw new InvalidOperationException($"Import session must be in state {expectedStatus}.");
        }

        if (IsExpired(nowUtc))
        {
            throw new InvalidOperationException("Import session has expired.");
        }
    }

    private void AdvanceRevision()
    {
        Revision = checked(Revision + 1);
    }

    private static void RequireUtc(DateTime nowUtc)
    {
        if (nowUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("UTC time is required.", nameof(nowUtc));
        }
    }
}
