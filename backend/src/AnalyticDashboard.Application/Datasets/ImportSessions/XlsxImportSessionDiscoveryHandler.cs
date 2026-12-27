using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class XlsxImportSessionDiscoveryHandler
{
    private readonly IImportSessionRepository _repository;
    private readonly IXlsxImportSessionReader _reader;
    private readonly TimeProvider _timeProvider;

    public XlsxImportSessionDiscoveryHandler(
        IImportSessionRepository repository,
        IXlsxImportSessionReader reader,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _reader = reader;
        _timeProvider = timeProvider;
    }

    public Task<XlsxImportSessionDiscoveryResult<XlsxWorkbookMetadata>> ReadMetadataAsync(
        Guid sessionId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        return ReadAsync(
            sessionId,
            ownerId,
            _reader.ReadMetadataAsync,
            cancellationToken
        );
    }

    public Task<XlsxImportSessionDiscoveryResult<XlsxCellRange?>> DetectUsedRangeAsync(
        Guid sessionId,
        Guid ownerId,
        string sheetName,
        CancellationToken cancellationToken)
    {
        return ReadAsync(
            sessionId,
            ownerId,
            (key, ct) => _reader.DetectUsedRangeAsync(key, sheetName, ct),
            cancellationToken
        );
    }

    private async Task<XlsxImportSessionDiscoveryResult<T>> ReadAsync<T>(
        Guid sessionId,
        Guid ownerId,
        Func<string, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var session = await _repository.GetByIdAndOwnerAsync(
            sessionId,
            ownerId,
            cancellationToken
        );

        if (session is null || session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new XlsxImportSessionDiscoveryResult<T>.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready || session.SourceFormat != ImportSourceFormat.Xlsx)
        {
            return new XlsxImportSessionDiscoveryResult<T>.Conflict();
        }

        T value;

        try
        {
            value = await operation(session.SourceStorageKey, cancellationToken);
        }
        catch (XlsxPreviewException exception)
        {
            return new XlsxImportSessionDiscoveryResult<T>.Failed(
                exception.Failure,
                exception.Message
            );
        }

        if (session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new XlsxImportSessionDiscoveryResult<T>.NotFound();
        }

        return new XlsxImportSessionDiscoveryResult<T>.Success(session.Revision, value);
    }
}
