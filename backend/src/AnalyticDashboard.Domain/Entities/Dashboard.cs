namespace AnalyticDashboard.Domain.Entities;

public sealed class Dashboard
{
    public Guid Id { get; private set; }

    public Guid OwnerId { get; private set; }

    public string Name { get; private set; }

    public long Revision { get; private set; }
    public long VisualRevision { get; private set; }
    public Guid? ThumbnailPublicationId { get; private set; }
    public string? ThumbnailSha256 { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? LastUpdatedAtUtc { get; private set; }

    public const int MaxNameLength = 100;

    public Dashboard(
        Guid ownerId,
        string? name)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("OwnerId cannot be empty.", nameof(ownerId));
        }

        Id = Guid.NewGuid();
        OwnerId = ownerId;
        Name = NormalizeName(name);
        Revision = 0;
        CreatedAtUtc = DateTime.UtcNow;
        LastUpdatedAtUtc = CreatedAtUtc;
    }

    public bool Rename(string? name, DateTime nowUtc)
    {
        var normalizedName = NormalizeName(name);
        if (Name == normalizedName)
        {
            return false;
        }

        Name = normalizedName;
        MarkUpdated(nowUtc);
        return true;
    }

    public void MarkUpdated(DateTime nowUtc)
    {
        LastUpdatedAtUtc = nowUtc;
    }

    private static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidEntityNameException(
                nameof(Dashboard),
                "Dashboard name cannot be empty.");
        }

        name = name.Trim();

        if (name.EnumerateRunes().Count() > MaxNameLength)
        {
            throw new InvalidEntityNameException(
                nameof(Dashboard),
                $"Dashboard name cannot be longer than {MaxNameLength} characters.");
        }

        if (name.Contains('\0'))
        {
            throw new InvalidEntityNameException(nameof(Dashboard), "Dashboard name cannot contain a null character.");
        }

        return name;
    }

    public void PublishThumbnail(Guid publicationId, string sha256)
    {
        ThumbnailPublicationId = publicationId;
        ThumbnailSha256 = sha256;
    }

    public void AdvanceVisualRevision()
    {
        VisualRevision = checked(VisualRevision + 1);
        ThumbnailPublicationId = null;
        ThumbnailSha256 = null;
    }

    public void AdvanceRevision()
    {
        Revision = checked(Revision + 1);
    }
}
