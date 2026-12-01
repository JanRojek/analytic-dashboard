using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Domain.Entities;

using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class ImportSessionService
{
    private readonly IImportSessionRepository _repository;
    private readonly IImportSessionLifecycleStore _lifecycleStore;
    private readonly IFileStorage _fileStorage;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ImportSessionService> _logger;

    public ImportSessionService(
        IImportSessionRepository repository,
        IImportSessionLifecycleStore lifecycleStore,
        IFileStorage fileStorage,
        TimeProvider timeProvider,
        ILogger<ImportSessionService> logger)
    {
        _repository = repository;
        _lifecycleStore = lifecycleStore;
        _fileStorage = fileStorage;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<CreateImportSessionResult> UploadAsync(
        Guid projectId,
        Guid ownerId,
        Stream fileStream,
        string fileName,
        long fileSizeBytes,
        CancellationToken cancellationToken)
    {
        var originalFileName = Path.GetFileName(fileName.Replace('\\', '/'));

        if (string.IsNullOrWhiteSpace(originalFileName)
            || originalFileName.Any(char.IsControl)
            || originalFileName.EnumerateRunes().Count() > DatasetVersion.MaxOriginalFileNameLength
            || !string.Equals(
                Path.GetExtension(originalFileName),
                ".csv",
                StringComparison.OrdinalIgnoreCase
            ))
        {
            return new CreateImportSessionResult.InvalidFile(
                "A valid CSV file name is required."
            );
        }

        if (fileSizeBytes <= 0 || fileSizeBytes > ImportSessionLimits.MaxCsvFileBytes)
        {
            return new CreateImportSessionResult.InvalidFile(
                "CSV size must be between 1 byte and 1 GiB."
            );
        }

        var result = await _lifecycleStore.CreateAsync(
            projectId,
            ownerId,
            originalFileName,
            fileSizeBytes,
            cancellationToken
        );

        if (result is not CreateImportSessionResult.Created created)
        {
            return result;
        }

        var session = created.Session;

        try
        {
            await _fileStorage.SaveAsync(
                session.SourceStorageKey,
                fileStream,
                cancellationToken
            );

            var ready = await _lifecycleStore.MarkReadyAsync(
                session.Id,
                projectId,
                ownerId,
                cancellationToken
            );

            if (ready is null)
            {
                await TryCancelFailedUploadAsync(session, ownerId);

                return new CreateImportSessionResult.SessionUnavailable();
            }

            return new CreateImportSessionResult.Created(ready);
        }
        catch
        {
            await TryCancelFailedUploadAsync(session, ownerId);
            throw;
        }
    }

    public async Task<GetImportSessionResult> GetAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        var session = await _repository.GetByIdAndProjectOwnerAsync(
            sessionId,
            projectId,
            ownerId,
            cancellationToken
        );

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        return session is not null && !session.IsExpired(now)
            ? new GetImportSessionResult.Found(session)
            : new GetImportSessionResult.NotFound();
    }

    public Task<CancelImportSessionResult> CancelAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return _lifecycleStore.CancelAsync(
            sessionId,
            projectId,
            ownerId,
            cancellationToken
        );
    }

    private async Task TryCancelFailedUploadAsync(ImportSession session, Guid ownerId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        try
        {
            await _lifecycleStore.CancelAsync(
                session.Id,
                session.ProjectId,
                ownerId,
                timeout.Token
            );
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Could not cancel import session {SessionId} after upload failure. ErrorType {ErrorType}.",
                session.Id,
                exception.GetType().Name
            );
        }
    }
}
