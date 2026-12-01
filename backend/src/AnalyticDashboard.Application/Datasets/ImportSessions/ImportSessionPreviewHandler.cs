using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class ImportSessionPreviewHandler
{
    private readonly IImportSessionRepository _repository;
    private readonly ICsvImportPreviewReader _reader;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public ImportSessionPreviewHandler(
        IImportSessionRepository repository,
        ICsvImportPreviewReader reader,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _reader = reader;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<ImportSessionPreviewResult> HandleAsync(
        Guid sessionId,
        Guid projectId,
        Guid ownerId,
        long expectedRevision,
        CsvImportConfiguration? configuration,
        CancellationToken cancellationToken)
    {
        var session = await _repository.GetByIdAndProjectOwnerAsync(
            sessionId,
            projectId,
            ownerId,
            cancellationToken
        );

        if (session is null || session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new ImportSessionPreviewResult.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready)
        {
            return new ImportSessionPreviewResult.Conflict();
        }

        if (session.Revision != expectedRevision)
        {
            return new ImportSessionPreviewResult.Conflict();
        }

        CsvImportPreview preview;

        try
        {
            preview = await _reader.ReadAsync(
                session.SourceStorageKey,
                configuration,
                cancellationToken
            );
        }
        catch (CsvPreviewException exception)
        {
            return new ImportSessionPreviewResult.Failed(
                exception.Failure,
                exception.Message
            );
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (session.IsExpired(now))
        {
            return new ImportSessionPreviewResult.NotFound();
        }

        CsvImportPlan plan;

        try
        {
            plan = new CsvImportPlan(
                preview.Configuration,
                preview.Columns.Select(column => new CsvImportColumn(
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
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (OptimisticConcurrencyException)
        {
            return new ImportSessionPreviewResult.Conflict();
        }

        return new ImportSessionPreviewResult.Success(session.Revision, preview);
    }
}

public abstract record ImportSessionPreviewResult
{
    public sealed record Success(long Revision, CsvImportPreview Preview)
        : ImportSessionPreviewResult;

    public sealed record NotFound : ImportSessionPreviewResult;

    public sealed record Conflict : ImportSessionPreviewResult;

    public sealed record Failed(CsvPreviewFailure Failure, string Message)
        : ImportSessionPreviewResult;
}
