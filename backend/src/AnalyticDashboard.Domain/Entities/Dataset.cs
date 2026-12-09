namespace AnalyticDashboard.Domain.Entities;

public sealed class Dataset
{
    public const int MaxNameLength = 200;

    public Guid Id { get; private set; }

    public Guid OwnerId { get; private set; }

    public Guid? CurrentVersionId { get; private set; }

    public string Name { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? LastUpdatedAtUtc { get; private set; }

    public Dataset(
        Guid ownerId,
        string name)
        : this(Guid.NewGuid(), ownerId, name)
    {
    }

    public Dataset(
        Guid id,
        Guid ownerId,
        string name)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Dataset id cannot be empty.", nameof(id));
        }

        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("OwnerId cannot be empty.", nameof(ownerId));
        }

        Id = id;
        OwnerId = ownerId;
        Name = NormalizeName(name);
        CreatedAtUtc = DateTime.UtcNow;
        LastUpdatedAtUtc = CreatedAtUtc;
    }

    public bool Rename(string? name, DateTime nowUtc)
    {
        var normalizedName = NormalizeName(name);
        if (string.Equals(Name, normalizedName, StringComparison.Ordinal))
        {
            return false;
        }

        Name = normalizedName;
        LastUpdatedAtUtc = nowUtc;

        return true;
    }

    private static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidEntityNameException(nameof(Dataset), "Dataset name cannot be empty.");
        }

        name = name.Trim();

        if (name.EnumerateRunes().Count() > MaxNameLength)
        {
            throw new InvalidEntityNameException(
                nameof(Dataset),
                $"Dataset name cannot be longer than {MaxNameLength} characters."
            );
        }

        if (name.Contains('\0'))
        {
            throw new InvalidEntityNameException(nameof(Dataset), "Dataset name cannot contain a null character.");
        }

        return name;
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
        LastUpdatedAtUtc = DateTime.UtcNow;
    }
}
