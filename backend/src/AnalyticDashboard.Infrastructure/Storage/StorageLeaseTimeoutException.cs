namespace AnalyticDashboard.Infrastructure.Storage;

public sealed class StorageLeaseTimeoutException(OperationCanceledException cause)
    : TimeoutException("Timed out waiting for a storage lease.", cause);
