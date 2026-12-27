using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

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
        var session = await _repository.GetByIdAndOwnerAsync(
            query.SessionId,
            query.OwnerId,
            cancellationToken
        );

        if (session is null || session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new GetImportSessionRawPreviewResult.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready
            || !session.SourceFormat.IsDelimitedText()
            || (session.Configuration is not null
            && session.Configuration is not DelimitedTextImportConfiguration))
        {
            return new GetImportSessionRawPreviewResult.Conflict();
        }

        CsvRawPreview preview;

        try
        {
            preview = await _reader.ReadRawAsync(
                session.SourceStorageKey,
                query.Encoding ?? (session.Configuration as DelimitedTextImportConfiguration)?.Encoding,
                query.Offset,
                query.SkipLeadingLines,
                cancellationToken
            );
        }
        catch (CsvPreviewException exception)
        {
            return new GetImportSessionRawPreviewResult.Failed(
                exception.Failure,
                exception.Message,
                exception.Alternatives
            );
        }

        if (session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new GetImportSessionRawPreviewResult.NotFound();
        }

        return new GetImportSessionRawPreviewResult.Success(session.Revision, preview);
    }
}
