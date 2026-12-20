namespace AnalyticDashboard.Infrastructure.Storage;

public sealed class LocalStagedFile : IAsyncDisposable
{
    private readonly FileStream _lease;
    private int _disposed;

    internal LocalStagedFile(LocalFileStorage owner, string path, FileStream lease)
    {
        Owner = owner;
        Path = path;
        _lease = lease;
    }

    internal LocalFileStorage Owner { get; }
    internal string Path { get; }

    internal void EnsureAvailable()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                File.Delete(Path);
            }
            finally
            {
                await _lease.DisposeAsync();
            }
        }
    }
}
