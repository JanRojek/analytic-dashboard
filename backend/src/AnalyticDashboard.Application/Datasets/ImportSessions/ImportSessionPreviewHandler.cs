using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class ImportSessionPreviewHandler
{
    private readonly IImportSessionRepository _repository;
    private readonly ICsvImportPreviewReader _reader;
    private readonly TimeProvider _timeProvider;

    public ImportSessionPreviewHandler(
        IImportSessionRepository repository,
        ICsvImportPreviewReader reader,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _reader = reader;
        _timeProvider = timeProvider;
    }

    public async Task<ImportSessionPreviewResult> HandleAsync(
        Guid sessionId,
        Guid ownerId,
        long expectedRevision,
        DelimitedTextImportConfiguration? configuration,
        IReadOnlyList<string?>? columnNames,
        CancellationToken cancellationToken,
        CsvFileEncoding? encoding = null)
    {
        var session = await _repository.GetByIdAndOwnerAsync(
            sessionId,
            ownerId,
            cancellationToken
        );

        if (session is null || session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new ImportSessionPreviewResult.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready
            || !session.SourceFormat.IsDelimitedText()
            || session.Revision != expectedRevision)
        {
            return new ImportSessionPreviewResult.Conflict();
        }

        CsvImportPreview preview;

        try
        {
            preview = await _reader.ReadAsync(
                session.SourceStorageKey,
                configuration,
                columnNames,
                cancellationToken,
                encoding
            );
        }
        catch (CsvPreviewException exception)
        {
            return new ImportSessionPreviewResult.Failed(
                exception.Failure,
                exception.Message,
                exception.Alternatives
            );
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (session.IsExpired(now))
        {
            return new ImportSessionPreviewResult.NotFound();
        }

        DelimitedTextImportPlan plan;

        try
        {
            plan = new DelimitedTextImportPlan(
                preview.Configuration,
                preview.Columns.Select(column => new ImportColumnDefinition(
                    column.Name,
                    column.ImportType
                )).ToArray()
            );
        }
        catch (ArgumentException)
        {
            return new ImportSessionPreviewResult.Failed(
                CsvPreviewFailure.InvalidCsv,
                "The preview contains an unsupported column schema."
            );
        }

        session.SetPreview(plan, now);

        try
        {
            await _repository.SaveRevisionAsync(session, expectedRevision, cancellationToken);
        }
        catch (OptimisticConcurrencyException)
        {
            return new ImportSessionPreviewResult.Conflict();
        }

        return new ImportSessionPreviewResult.Success(session.Revision, preview);
    }
}
