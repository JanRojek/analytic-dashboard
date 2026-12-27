using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class XlsxImportSessionPreviewHandler
{
    private readonly IImportSessionRepository _repository;
    private readonly IXlsxImportSessionReader _reader;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public XlsxImportSessionPreviewHandler(
        IImportSessionRepository repository,
        IXlsxImportSessionReader reader,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _reader = reader;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<XlsxImportSessionPreviewResult> HandleAsync(
        Guid sessionId,
        Guid ownerId,
        long expectedRevision,
        XlsxImportConfiguration configuration,
        IReadOnlyList<string?>? columnNames,
        CancellationToken cancellationToken)
    {
        var session = await _repository.GetByIdAndOwnerAsync(
            sessionId,
            ownerId,
            cancellationToken
        );

        if (session is null || session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new XlsxImportSessionPreviewResult.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready
            || session.SourceFormat != ImportSourceFormat.Xlsx
            || session.Revision != expectedRevision)
        {
            return new XlsxImportSessionPreviewResult.Conflict();
        }

        if (columnNames is not null
            && (columnNames.Count != configuration.Range.ColumnCount
                || columnNames.Any(name => name is not null && !XlsxPreviewColumnName.IsValid(name))))
        {
            return new XlsxImportSessionPreviewResult.InvalidColumnNames();
        }

        XlsxImportPreview preview;

        try
        {
            preview = await _reader.ReadPreviewAsync(
                session.SourceStorageKey,
                configuration,
                cancellationToken
            );
        }
        catch (XlsxPreviewException exception)
        {
            return new XlsxImportSessionPreviewResult.Failed(
                exception.Failure,
                exception.Message
            );
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (session.IsExpired(now))
        {
            return new XlsxImportSessionPreviewResult.NotFound();
        }

        if (columnNames is not null)
        {
            var columns = preview.Columns.Select((column, index) =>
                columnNames[index] is { } name
                    ? column with { Name = name, NameWasOverridden = true }
                    : column
            ).ToArray();

            if (columns.Select(column => column.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
            {
                return new XlsxImportSessionPreviewResult.InvalidColumnNames();
            }

            preview = preview with { Columns = Array.AsReadOnly(columns) };
        }

        XlsxImportPlan plan;

        try
        {
            plan = new XlsxImportPlan(
                preview.Configuration,
                preview.Columns.Select(column => new ImportColumnDefinition(
                    column.Name,
                    column.SuggestedType
                )).ToArray()
            );
        }
        catch (ArgumentException)
        {
            return new XlsxImportSessionPreviewResult.Failed(
                XlsxPreviewFailure.InvalidColumnSchema,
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
            return new XlsxImportSessionPreviewResult.Conflict();
        }

        return new XlsxImportSessionPreviewResult.Success(session.Revision, preview);
    }
}
