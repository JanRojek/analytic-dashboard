using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Storage;

public sealed partial class LocalFileStorage
{
    private const string StagedFileExtension = ".stage";
    private string StagingDirectory => Path.Combine(_rootPath, ProtocolDirectory, "staging");

    public Task<LocalStagedFile> StageAsync(Stream content, CancellationToken cancellationToken) =>
        StageAsync(content, Guid.NewGuid(), null, cancellationToken);

    internal async Task<LocalStagedFile> StageAsync(
        Stream content,
        Guid stagingId,
        Func<CancellationToken, Task>? checkReservation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();

        var fileName = stagingId.ToString("N") + StagedFileExtension;
        var path = Path.Combine(StagingDirectory, fileName);
        var leasePath = GetStagingLeasePath(fileName);
        var lease = await AcquireStagingLeaseAsync(leasePath, cancellationToken);

        try
        {
            // A cleanup can win between reservation and acquisition of this lease.
            if (checkReservation is not null)
            {
                await checkReservation(cancellationToken);
            }

            RejectReparsePoints(path);
            var output = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );

            try
            {
                await using (output)
                {
                    _logger.LogDebug("Local storage staging file {StagingId} opened.", stagingId);
                    await content.CopyToAsync(output, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                    output.Flush(flushToDisk: true);
                }
            }
            catch (Exception writeException)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception cleanupException)
                {
                    throw new AggregateException(
                        "Storage staging failed and cleanup of its partial file also failed.",
                        writeException,
                        cleanupException
                    );
                }
                throw;
            }

            return new LocalStagedFile(this, path, lease);
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    internal async Task<bool> TryWithStagingCleanupLeaseAsync(
        Guid stagingId,
        Func<string, CancellationToken, Task<bool>> operation,
        CancellationToken cancellationToken)
    {
        var fileName = stagingId.ToString("N") + StagedFileExtension;
        var leasePath = GetStagingLeasePath(fileName);
        CreateStorageDirectory(Path.GetDirectoryName(leasePath)!);
        RejectReparsePoints(leasePath);
        FileStream lease;
        try
        {
            lease = OpenControl(leasePath, FileMode.OpenOrCreate);
        }
        catch (IOException exception) when (IsSharingViolation(exception))
        {
            return false;
        }

        await using (lease)
        {
            return await operation(Path.Combine(StagingDirectory, fileName), cancellationToken);
        }
    }

    internal IEnumerable<string> EnumerateStagedFiles()
    {
        var directory = StagingDirectory;
        RejectReparsePoints(directory);
        return Directory.Exists(directory) ? Directory.EnumerateFiles(directory) : [];
    }

    internal bool TryDeleteOrphanedStagedFile(string path)
    {
        var fileName = Path.GetFileName(path);
        // Older files have no lease protocol. Their id alone cannot prove that an install has stopped.
        if (!fileName.EndsWith(StagedFileExtension, StringComparison.Ordinal)
            || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(fileName), "N", out _))
        {
            return false;
        }

        path = Path.Combine(StagingDirectory, fileName);
        var leasePath = GetStagingLeasePath(fileName);
        RejectReparsePoints(leasePath);
        RejectReparsePoints(path);
        try
        {
            using var lease = OpenControl(leasePath, FileMode.Open);
            File.Delete(path);
            return true;
        }
        catch (IOException exception) when (IsSharingViolation(exception)
            || exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private string GetStagingLeasePath(string fileName) =>
        Path.Combine(StagingDirectory, "leases", fileName[..1]);

    private async Task<FileStream> AcquireStagingLeaseAsync(string path, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(directory))
        {
            CreateStorageDirectory(directory);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RejectReparsePoints(path);
            try
            {
                try
                {
                    return OpenSharedControl(path);
                }
                catch (FileNotFoundException)
                {
                    using var created = OpenControl(path, FileMode.CreateNew);
                }
            }
            catch (IOException exception) when (IsAlreadyExists(exception))
            {
            }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            }
        }
    }
}
