using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Storage;

public sealed partial class LocalFileStorage
{
    private const string ProtocolDirectory = ".aperture-storage";
    private static readonly byte[] OpenState = "AP_NS_O1"u8.ToArray();
    private static readonly byte[] ClosedState = "AP_NS_C1"u8.ToArray();

    public async Task InstallAsync(
        LocalStagedFile stagedFile,
        string storageKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stagedFile);
        stagedFile.EnsureAvailable();
        if (!ReferenceEquals(stagedFile.Owner, this))
        {
            throw new ArgumentException("The staged file belongs to another storage instance.", nameof(stagedFile));
        }

        var target = ResolvePath(storageKey);
        var datasetId = GetDatasetNamespace(storageKey);
        if (datasetId.HasValue && storageKey.Split('/').Length < 3)
        {
            throw new ArgumentException("A file key must be inside the dataset namespace.", nameof(storageKey));
        }
        await using var guard = datasetId is { } id
            ? await AcquireNamespaceAsync(id, create: true, cancellationToken)
            : null;

        if (guard is not null)
        {
            if (guard.Created && guard.Stream.Length == 0)
            {
                WriteState(guard.Stream, OpenState);
            }
            ThrowIfNotOpen(ReadState(guard.Stream));
            _logger.LogDebug("Local storage namespace {NamespaceId} installation lock acquired.", datasetId);
        }

        cancellationToken.ThrowIfCancellationRequested();
        CreateStorageDirectory(Path.GetDirectoryName(target)!);
        RejectReparsePoints(stagedFile.Path);
        AtomicFileInstall.Move(stagedFile.Path, target);
        _logger.LogDebug("Local storage namespace {NamespaceId} file installation completed.", datasetId);
    }

    public async Task CloseNamespaceAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        await using var guard = await AcquireNamespaceAsync(datasetId, create: true, cancellationToken);
        _logger.LogDebug("Local storage namespace {NamespaceId} closure lock acquired.", datasetId);
        WriteClosedState(guard!.Stream);
        _logger.LogDebug("Local storage namespace {NamespaceId} closure persisted.", datasetId);
    }

    public async Task<LocalStorageNamespaceState> GetNamespaceStateAsync(
        Guid datasetId,
        CancellationToken cancellationToken)
    {
        await using var guard = await AcquireNamespaceAsync(datasetId, create: false, cancellationToken);
        return guard is null ? LocalStorageNamespaceState.Uninitialized : ReadState(guard.Stream);
    }

    public async Task<TResult> ExecuteWithReadLeaseAsync<TResult>(
        string storageKey,
        Func<string, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var path = ResolvePath(storageKey);
        var datasetId = GetDatasetNamespace(storageKey)
            ?? throw new ArgumentException("A read lease requires a dataset storage key.", nameof(storageKey));
        if (storageKey.Split('/').Length < 3)
        {
            throw new ArgumentException("A read lease requires a file key inside the dataset namespace.", nameof(storageKey));
        }

        var guard = await WithLeaseDeadlineAsync(async token =>
        {
            var guard = await AcquireSharedNamespaceAsync(datasetId, token);
            if (guard is null)
            {
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("The dataset artifact does not exist.", path);
                }
                await InitializeLegacyReadNamespaceAsync(datasetId, token);
                guard = await AcquireSharedNamespaceAsync(datasetId, token)
                    ?? throw new IOException("Dataset namespace marker disappeared during read acquisition.");
            }

            return guard;
        }, cancellationToken);

        await using (guard)
        {
            ThrowIfNotOpen(ReadState(guard.Stream));
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("The dataset artifact does not exist.", path);
            }
            return await operation(path, cancellationToken);
        }
    }

    internal Task<TResult> ExecuteWithReadLeaseAsync<TResult>(
        string sourceKey,
        string artifactKey,
        Func<string, string, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var datasetId = GetDatasetNamespace(sourceKey);
        if (datasetId is null || GetDatasetNamespace(artifactKey) != datasetId
            || artifactKey.Split('/').Length < 3 || artifactKey == sourceKey)
        {
            throw new ArgumentException("Both files must be inside the same dataset namespace.");
        }

        return ExecuteWithReadLeaseAsync(sourceKey, (sourcePath, token) =>
        {
            var artifactPath = ResolvePath(artifactKey);
            if (!File.Exists(artifactPath))
            {
                throw new FileNotFoundException("The validated artifact does not exist.", artifactPath);
            }

            _logger.LogDebug("Local storage paired read lease acquired for {NamespaceId}.", datasetId);
            return operation(sourcePath, artifactPath, token);
        }, cancellationToken);
    }

    internal async Task DeleteRetiredArtifactAsync(
        Guid datasetId,
        string storageKey,
        string stagedPath,
        CancellationToken cancellationToken)
    {
        if (GetDatasetNamespace(storageKey) != datasetId || storageKey.Split('/').Length < 3)
        {
            throw new ArgumentException("The artifact must be inside its dataset namespace.");
        }

        await using var guard = await AcquireNamespaceAsync(datasetId, create: false, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        DeleteArtifactFile(stagedPath);
        DeleteArtifactFile(ResolvePath(storageKey));
    }

    private static void DeleteArtifactFile(string path)
    {
        RejectReparsePoints(path);
        try
        {
            File.Delete(path);
            AtomicFileInstall.FlushDirectory(Path.GetDirectoryName(path)!);
        }
        catch (DirectoryNotFoundException)
        {
            // A whole-dataset cleanup may already have removed the directory.
        }
    }

    private async Task InitializeLegacyReadNamespaceAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        await using var guard = await AcquireNamespaceAsync(datasetId, create: true, cancellationToken);
        if (guard!.Created && guard.Stream.Length == 0)
        {
            WriteState(guard.Stream, OpenState);
        }
        ThrowIfNotOpen(ReadState(guard.Stream));
    }

    internal TimeProvider LeaseClock { get; init; } = TimeProvider.System;

    private async Task<T> WithLeaseDeadlineAsync<T>(
        Func<CancellationToken, Task<T>> acquire,
        CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30), LeaseClock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            return await acquire(linked.Token);
        }
        catch (OperationCanceledException exception) when (deadline.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new StorageLeaseTimeoutException(exception);
        }
    }

    private async Task<NamespaceGuard?> AcquireSharedNamespaceAsync(
        Guid datasetId,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(_rootPath, ProtocolDirectory, "namespaces", datasetId.ToString("N"));
        var reportedBusy = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RejectReparsePoints(path);
            try
            {
                return new NamespaceGuard(OpenSharedControl(path), created: false);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                if (!reportedBusy)
                {
                    _logger.LogDebug("Local storage namespace {NamespaceId} shared lock is busy.", datasetId);
                    reportedBusy = true;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            }
        }
    }

    private static FileStream OpenSharedControl(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.None);
        try
        {
            AtomicFileInstall.RequireSharedLock(stream);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private async Task<NamespaceGuard?> AcquireNamespaceAsync(
        Guid datasetId,
        bool create,
        CancellationToken cancellationToken)
    {
        if (datasetId == Guid.Empty)
        {
            throw new ArgumentException("Dataset namespace cannot be empty.", nameof(datasetId));
        }
        var directory = Path.Combine(_rootPath, ProtocolDirectory, "namespaces");
        if (create)
        {
            CreateStorageDirectory(directory);
        }
        var path = Path.Combine(directory, datasetId.ToString("N"));
        var reportedBusy = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RejectReparsePoints(path);
            try
            {
                if (create)
                {
                    try
                    {
                        return new NamespaceGuard(OpenControl(path, FileMode.CreateNew), created: true);
                    }
                    catch (IOException exception) when (IsAlreadyExists(exception))
                    {
                    }
                }
                return new NamespaceGuard(OpenControl(path, FileMode.Open), created: false);
            }
            catch (FileNotFoundException) when (!create)
            {
                return null;
            }
            catch (DirectoryNotFoundException) when (!create)
            {
                return null;
            }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                if (!reportedBusy)
                {
                    _logger.LogDebug("Local storage namespace {NamespaceId} lock is busy.", datasetId);
                    reportedBusy = true;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            }
        }
    }

    private static FileStream OpenControl(string path, FileMode mode)
    {
        var stream = new FileStream(path, mode, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);
        try
        {
            AtomicFileInstall.RequireExclusiveLock(stream);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static bool IsAlreadyExists(IOException exception)
    {
        var code = exception.HResult & 0xffff;
        return code is 80 or 183 || !OperatingSystem.IsWindows() && code == 17;
    }

    private static bool IsSharingViolation(IOException exception)
    {
        var code = exception.HResult & 0xffff;
        return code is 32 or 33 || !OperatingSystem.IsWindows() && code == 11;
    }

    private static LocalStorageNamespaceState ReadState(FileStream stream)
    {
        if (stream.Length == OpenState.Length + ClosedState.Length)
        {
            Span<byte> closed = stackalloc byte[ClosedState.Length];
            stream.Position = OpenState.Length;
            stream.ReadExactly(closed);
            return closed.SequenceEqual(ClosedState)
                ? LocalStorageNamespaceState.Closed
                : LocalStorageNamespaceState.Unknown;
        }
        if (stream.Length != OpenState.Length)
        {
            return LocalStorageNamespaceState.Unknown;
        }
        Span<byte> state = stackalloc byte[OpenState.Length];
        stream.Position = 0;
        stream.ReadExactly(state);
        if (state.SequenceEqual(OpenState))
        {
            return LocalStorageNamespaceState.Open;
        }
        return LocalStorageNamespaceState.Unknown;
    }

    private static void WriteClosedState(FileStream stream)
    {
        stream.Position = OpenState.Length;
        stream.Write(ClosedState);
        stream.SetLength(OpenState.Length + ClosedState.Length);
        stream.Flush(flushToDisk: true);
        AtomicFileInstall.FlushDirectory(Path.GetDirectoryName(stream.Name)!);
    }

    private static void WriteState(FileStream stream, byte[] state)
    {
        stream.Position = 0;
        stream.Write(state);
        stream.SetLength(state.Length);
        stream.Flush(flushToDisk: true);
        AtomicFileInstall.FlushDirectory(Path.GetDirectoryName(stream.Name)!);
    }

    private static void ThrowIfNotOpen(LocalStorageNamespaceState state)
    {
        if (state == LocalStorageNamespaceState.Closed)
        {
            throw new StorageNamespaceClosedException();
        }
        if (state == LocalStorageNamespaceState.Unknown)
        {
            throw new IOException("The storage namespace state is unknown; installation is not permitted.");
        }
    }

    private void CreateStorageDirectory(string path)
    {
        RejectReparsePoints(path);
        Directory.CreateDirectory(path);
        RejectReparsePoints(path);
        if (OperatingSystem.IsLinux())
        {
            for (var current = path; current is not null; current = Path.GetDirectoryName(current))
            {
                AtomicFileInstall.FlushDirectory(current);
                if (current == _rootPath)
                {
                    var parent = Path.GetDirectoryName(current);
                    if (parent is not null)
                    {
                        AtomicFileInstall.FlushDirectory(parent);
                    }
                    break;
                }
            }
        }
    }

    private sealed class NamespaceGuard : IAsyncDisposable
    {
        public NamespaceGuard(FileStream stream, bool created)
        {
            Stream = stream;
            Created = created;
        }

        public FileStream Stream { get; }
        public bool Created { get; }
        public ValueTask DisposeAsync() => Stream.DisposeAsync();
    }
}
