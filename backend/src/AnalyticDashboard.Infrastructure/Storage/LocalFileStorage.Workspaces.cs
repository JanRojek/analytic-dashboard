using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Storage;

public sealed partial class LocalFileStorage
{
    private string WorkspaceRoot => Path.Combine(_rootPath, ProtocolDirectory, "workspaces");

    internal async Task<Workspace> CreateWorkspaceAsync(CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var name = id.ToString("N");
        var lease = await WithLeaseDeadlineAsync(
            token => AcquireStagingLeaseAsync(GetStagingLeasePath(name), token), cancellationToken);
        try
        {
            var path = Path.Combine(WorkspaceRoot, name);
            RejectReparsePoints(path);
            if (Directory.Exists(path))
            {
                throw new IOException("The import workspace already exists.");
            }
            CreateStorageDirectory(path);
            return new Workspace(this, id, new DirectoryInfo(path), lease);
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    internal IEnumerable<Guid> EnumerateWorkspaces()
    {
        RejectReparsePoints(WorkspaceRoot);
        if (!Directory.Exists(WorkspaceRoot))
        {
            yield break;
        }

        foreach (var path in Directory.EnumerateDirectories(WorkspaceRoot))
        {
            var name = Path.GetFileName(path);
            if (Guid.TryParseExact(name, "N", out var id) && name == id.ToString("N"))
            {
                yield return id;
            }
        }
    }

    internal Task<bool> TryDeleteOrphanedWorkspaceAsync(Guid id, CancellationToken cancellationToken) =>
        TryWithStagingCleanupLeaseAsync(id, (_, ct) =>
        {
            DeleteWorkspace(id, ct);
            return Task.FromResult(true);
        }, cancellationToken);

    internal void DeleteWorkspace(Guid id, CancellationToken cancellationToken)
    {
        var path = Path.Combine(WorkspaceRoot, id.ToString("N"));
        RejectReparsePoints(path);
        if (Directory.Exists(path))
        {
            DeleteTree(path, cancellationToken);
            AtomicFileInstall.FlushDirectory(WorkspaceRoot);
        }
    }

    private static void DeleteTree(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Reparse points are not supported in import workspaces.");
            }
            if ((attributes & FileAttributes.Directory) != 0)
            {
                DeleteTree(entry, cancellationToken);
            }
            else
            {
                File.Delete(entry);
            }
        }
        Directory.Delete(path);
    }

    internal sealed class Workspace(LocalFileStorage owner, Guid id, DirectoryInfo directory, FileStream lease)
        : IDisposable
    {
        internal Guid Id => id;
        internal DirectoryInfo Directory => directory;

        public void Dispose()
        {
            using (lease)
            {
                try
                {
                    owner._logger.LogDebug("Releasing import workspace {WorkspaceId}.", id);
                    owner.DeleteWorkspace(id, CancellationToken.None);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    owner._logger.LogWarning(exception, "Import workspace {WorkspaceId} will be retried.", id);
                }
            }
        }
    }
}
