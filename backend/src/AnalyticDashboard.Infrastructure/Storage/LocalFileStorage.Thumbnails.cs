namespace AnalyticDashboard.Infrastructure.Storage;

public sealed partial class LocalFileStorage
{
    internal static string ThumbnailKey(Guid dashboardId, Guid publicationId) =>
        $"dashboard-thumbnails/{dashboardId:N}-{publicationId:N}.webp";

    internal async Task<FileStream> AcquireThumbnailLockAsync(
        Guid dashboardId,
        CancellationToken cancellationToken)
    {
        // Keep 4096 stable lock names. Deleting a lock file can split synchronization on Linux.
        var directory = Path.Combine(_rootPath, ProtocolDirectory, "thumbnail-locks");
        CreateStorageDirectory(directory);
        var path = Path.Combine(directory, dashboardId.ToString("N")[..3]);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RejectReparsePoints(path);
            try
            {
                return OpenControl(path, FileMode.OpenOrCreate);
            }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            }
        }
    }

    internal void DeleteThumbnail(Guid dashboardId, Guid publicationId)
    {
        var path = ResolvePath(ThumbnailKey(dashboardId, publicationId));
        try
        {
            File.Delete(path);
            AtomicFileInstall.FlushDirectory(Path.GetDirectoryName(path)!);
        }
        catch (DirectoryNotFoundException) {}
    }

    internal async Task WriteUnpublishedThumbnailAsync(
        Guid dashboardId,
        Guid publicationId,
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken)
    {
        var path = ResolvePath(ThumbnailKey(dashboardId, publicationId));
        var directory = Path.GetDirectoryName(path)!;
        CreateStorageDirectory(directory);
        // The durable cleanup intent owns this file even if a process dies during the write.
        await using (var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await stream.WriteAsync(bytes, cancellationToken);
            stream.Flush(flushToDisk: true);
        }
        AtomicFileInstall.FlushDirectory(directory);
    }
}
