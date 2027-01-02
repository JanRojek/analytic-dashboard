using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Domain.Entities;

public sealed class ValidatedImportArtifact
{
    public const string CurrentConverterVersion = "delimited-parquet-v1";

    public Guid Id { get; private set; }
    public Guid OwnerId { get; private set; }
    public Guid SessionId { get; private set; }
    public long ValidatedRevision { get; private set; }
    public Guid DatasetId { get; private set; }
    public Guid DatasetVersionId { get; private set; }
    public ImportSourceFormat SourceFormat { get; private set; }
    public string SourceStorageKey { get; private set; } = null!;
    public string StorageKey { get; private set; } = null!;
    public string ConverterVersion { get; private set; } = null!;
    public int PlanFingerprintVersion { get; private set; }
    public string? PlanFingerprint { get; private set; }
    public string? PreparedContentSha256 { get; private set; }
    public string? ParquetSha256 { get; private set; }
    public long SizeBytes { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ReservationExpiresAtUtc { get; private set; }
    public Guid? JobId { get; private set; }
    public ValidatedImportArtifactState State { get; private set; }

    private ValidatedImportArtifact() {}

    public static ValidatedImportArtifact Reserve(
        ImportSession session,
        long expectedRevision,
        long reservedBytes,
        DateTime nowUtc,
        DateTime expiresAtUtc,
        Guid? workspaceId = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reservedBytes);
        if (expiresAtUtc.Kind != DateTimeKind.Utc || expiresAtUtc <= nowUtc
            || expiresAtUtc > session.ExpiresAtUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(expiresAtUtc));
        }

        if (session.Status != ImportSessionStatus.Ready || session.IsExpired(nowUtc)
            || session.Revision != expectedRevision || !session.SourceFormat.IsDelimitedText()
            || session.Plan is not DelimitedTextImportPlan)
        {
            throw new InvalidOperationException("An active delimited preview at the expected revision is required.");
        }

        var id = workspaceId ?? Guid.NewGuid();
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        return new ValidatedImportArtifact
        {
            Id = id,
            OwnerId = session.OwnerId,
            SessionId = session.Id,
            ValidatedRevision = checked(expectedRevision + 1),
            DatasetId = session.DatasetId,
            DatasetVersionId = session.DatasetVersionId,
            SourceFormat = session.SourceFormat,
            SourceStorageKey = session.SourceStorageKey,
            StorageKey = $"datasets/{session.DatasetId:N}/versions/{session.DatasetVersionId:N}/validated/{id:N}.parquet",
            ConverterVersion = CurrentConverterVersion,
            PlanFingerprintVersion = DelimitedPlanFingerprint.CurrentVersion,
            SizeBytes = reservedBytes,
            CreatedAtUtc = nowUtc,
            ReservationExpiresAtUtc = expiresAtUtc,
            State = ValidatedImportArtifactState.Reserved
        };
    }

    public void CompleteValidation(
        ImportSession session,
        DelimitedTextImportPlan plan,
        long parquetSizeBytes,
        string parquetSha256,
        DateTime nowUtc)
    {
        if (State != ValidatedImportArtifactState.Reserved || nowUtc >= ReservationExpiresAtUtc
            || !MatchesSession(session) || session.Revision != ValidatedRevision - 1)
        {
            throw new InvalidOperationException("The reservation is no longer valid for this session.");
        }

        if (parquetSizeBytes <= 0 || parquetSizeBytes > SizeBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(parquetSizeBytes));
        }

        if (parquetSha256 is not { Length: 64 } || !parquetSha256.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("Expected a SHA-256 digest.", nameof(parquetSha256));
        }

        if (plan.RepairSummary is null || !plan.PreservesLeadingFeff)
        {
            throw new ArgumentException("Current validation evidence is required.", nameof(plan));
        }

        var version = DelimitedPlanFingerprint.VersionFor(plan);
        var fingerprint = DelimitedPlanFingerprint.Compute(plan, version);
        session.SetValidatedPlanWithArtifact(plan, nowUtc);
        SizeBytes = parquetSizeBytes;
        ParquetSha256 = parquetSha256.ToUpperInvariant();
        PreparedContentSha256 = plan.ValidatedContentSha256;
        PlanFingerprintVersion = version;
        PlanFingerprint = fingerprint;
        State = ValidatedImportArtifactState.Ready;
    }

    public void Assign(ImportSession session, ImportJob job, DateTime nowUtc)
    {
        if (!IsReadyFor(session) || !MatchesJob(job) || job.Status != ImportJobStatus.Pending
            || job.RequiresValidatedArtifact)
        {
            throw new InvalidOperationException("The validated artifact does not match the session and job.");
        }

        session.ConfirmWithArtifact(job.Id, nowUtc);
        job.RequireValidatedArtifact();
        JobId = job.Id;
        State = ValidatedImportArtifactState.Assigned;
    }

    public bool IsReadyFor(ImportSession session) =>
        State == ValidatedImportArtifactState.Ready && MatchesSession(session)
        && session.RequiresValidatedArtifact && session.Revision == ValidatedRevision && MatchesPlan(session.Plan);

    public bool MatchesValidation(DelimitedTextImportPlan plan, long size, string digest) =>
        SizeBytes == size && ParquetSha256 == digest && MatchesPlan(plan);

    public bool IsAssignedTo(ImportJob job, Guid ownerId, Guid datasetId) =>
        State == ValidatedImportArtifactState.Assigned && JobId == job.Id && job.RequiresValidatedArtifact
        && OwnerId == ownerId && DatasetId == datasetId && MatchesJob(job);

    public void Publish(ImportJob job, Guid ownerId, DatasetVersion version, string? parquetSha256)
    {
        if (!IsAssignedTo(job, ownerId, version.DatasetId) || job.Status != ImportJobStatus.Running
            || version.Id != DatasetVersionId || version.SourceFormat != SourceFormat
            || version.Status != DatasetVersionStatus.Ready || version.StorageKey != StorageKey
            || version.ParquetFileSizeBytes != SizeBytes || parquetSha256 != ParquetSha256
            || version.RowCount != job.Plan!.ValidatedRowCount || version.ColumnCount != job.Plan.Columns.Count)
        {
            throw new InvalidOperationException("The publication does not match the assigned artifact.");
        }

        State = ValidatedImportArtifactState.Published;
    }

    public void Retire()
    {
        if (State is not (ValidatedImportArtifactState.Reserved or ValidatedImportArtifactState.Ready))
        {
            throw new InvalidOperationException("Only a reservation or a session artifact can be retired.");
        }

        State = ValidatedImportArtifactState.Retired;
    }

    public void RetireFailedJob(ImportJob job)
    {
        if (State != ValidatedImportArtifactState.Assigned || JobId != job.Id
            || job.Status != ImportJobStatus.Failed)
        {
            throw new InvalidOperationException("The assigned job must have failed permanently.");
        }

        State = ValidatedImportArtifactState.Retired;
    }

    public void DetachRetiredJob()
    {
        if (State != ValidatedImportArtifactState.Retired || JobId is null)
        {
            throw new InvalidOperationException("Only a retired artifact can outlive its deleted job.");
        }

        JobId = null;
    }

    private bool MatchesSession(ImportSession session) =>
        session.Id == SessionId && session.OwnerId == OwnerId && session.DatasetId == DatasetId
        && session.DatasetVersionId == DatasetVersionId && session.SourceFormat == SourceFormat
        && session.SourceStorageKey == SourceStorageKey;

    private bool MatchesJob(ImportJob job) =>
        job.DatasetVersionId == DatasetVersionId && job.SourceFormat == SourceFormat
        && job.SourceStorageKey == SourceStorageKey && MatchesPlan(job.Plan);

    private bool MatchesPlan(IImportPlan? plan) =>
        ConverterVersion == CurrentConverterVersion
        && plan is DelimitedTextImportPlan { ValidatedRowCount: not null, ValidatedContentSha256: not null } delimited
        && PlanFingerprintVersion == DelimitedPlanFingerprint.VersionFor(delimited)
        && delimited.ValidatedContentSha256 == PreparedContentSha256
        && DelimitedPlanFingerprint.Compute(delimited, PlanFingerprintVersion) == PlanFingerprint;
}
