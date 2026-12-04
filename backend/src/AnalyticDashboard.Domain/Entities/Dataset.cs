namespace AnalyticDashboard.Domain.Entities;

public sealed class Dataset
{
    public const int MaxNameLength = 200;

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid OwnerId { get; private set; }

    public Guid? CurrentVersionId { get; private set; }

    public string Name { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public Dataset(
        Guid projectId,
        Guid ownerId,
        string name)
        : this(Guid.NewGuid(), projectId, ownerId, name)
    {
    }

    public Dataset(
        Guid id,
        Guid projectId,
        Guid ownerId,
        string name)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Dataset id cannot be empty.", nameof(id));
        }

        if (projectId == Guid.Empty)
        {
            throw new ArgumentException(
                "ProjectId cannot be empty."
            );
        }

        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("OwnerId cannot be empty.", nameof(ownerId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException(
                "Dataset name cannot be empty."
            );
        }

        Id = id;
        ProjectId = projectId;
        OwnerId = ownerId;
        Name = name.Trim();
        CreatedAtUtc = DateTime.UtcNow;
    }

    public void PublishVersion(
        Guid versionId)
    {
        if (versionId == Guid.Empty)
        {
            throw new ArgumentException(
                "VersionId cannot be empty."
            );
        }

        CurrentVersionId = versionId;
    }
}
