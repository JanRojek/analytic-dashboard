using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class GetImportSessionRawPreviewHandler
{
    private readonly IImportSessionRepository _repository;
    private readonly ICsvImportPreviewReader _reader;
    private readonly TimeProvider _timeProvider;

    public GetImportSessionRawPreviewHandler(
        IImportSessionRepository repository,
        ICsvImportPreviewReader reader,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _reader = reader;
        _timeProvider = timeProvider;
    }

    public async Task<GetImportSessionRawPreviewResult> HandleAsync(
        GetImportSessionRawPreviewQuery query,
        CancellationToken cancellationToken)
    {
        var session = await _repository.GetByIdAndProjectOwnerAsync(
            query.SessionId,
            query.ProjectId,
            query.OwnerId,
            cancellationToken
        );

        if (session is null || session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new GetImportSessionRawPreviewResult.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready)
        {
            return new GetImportSessionRawPreviewResult.Conflict();
        }

        CsvRawPreview preview;

        try
        {
            preview = await _reader.ReadRawAsync(
                session.SourceStorageKey,
                query.Encoding ?? session.Configuration?.Encoding,
                query.Offset,
                query.SkipLeadingLines,
                cancellationToken
            );
        }
        catch (CsvPreviewException exception)
        {
            return new GetImportSessionRawPreviewResult.Failed(
                exception.Failure,
                exception.Message
            );
        }

        if (session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new GetImportSessionRawPreviewResult.NotFound();
        }

        return new GetImportSessionRawPreviewResult.Success(session.Revision, preview);
    }
}
