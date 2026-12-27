using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class XlsxImportSessionValidationHandler
{
    private readonly IImportSessionRepository _repository;
    private readonly IXlsxImportValidator _validator;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public XlsxImportSessionValidationHandler(
        IImportSessionRepository repository,
        IXlsxImportValidator validator,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _validator = validator;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<XlsxImportSessionValidationResult> HandleAsync(
        Guid sessionId,
        Guid ownerId,
        long expectedRevision,
        IReadOnlyList<string>? columnTypes,
        IReadOnlyList<XlsxManualCorrection>? manualCorrections,
        CancellationToken cancellationToken,
        IReadOnlyList<string?>? dateFormats = null)
    {
        var session = await _repository.GetByIdAndOwnerAsync(
            sessionId,
            ownerId,
            cancellationToken
        );

        if (session is null || session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            return new XlsxImportSessionValidationResult.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready
            || session.SourceFormat != ImportSourceFormat.Xlsx
            || session.Revision != expectedRevision
            || session.Plan is not XlsxImportPlan previewPlan)
        {
            return new XlsxImportSessionValidationResult.Conflict();
        }

        XlsxImportPlan plan;

        try
        {
            plan = previewPlan.WithTypes(columnTypes, dateFormats);
        }
        catch (ArgumentException)
        {
            return new XlsxImportSessionValidationResult.InvalidTypes();
        }

        if (manualCorrections is not null)
        {
            try
            {
                plan = plan.WithManualCorrections(manualCorrections);
            }
            catch (ArgumentException)
            {
                return new XlsxImportSessionValidationResult.InvalidManualCorrections();
            }
        }

        XlsxValidationSummary validation;

        try
        {
            validation = await _validator.ValidateAsync(
                session.SourceStorageKey,
                plan,
                cancellationToken
            );
        }
        catch (XlsxPreviewException exception)
        {
            return new XlsxImportSessionValidationResult.Failed(
                exception.Failure,
                exception.Message
            );
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (session.IsExpired(now))
        {
            return new XlsxImportSessionValidationResult.NotFound();
        }

        if (validation.Diagnostics.IssueCount > 0)
        {
            return new XlsxImportSessionValidationResult.InvalidCells(
                expectedRevision,
                plan.Columns,
                validation.Diagnostics
            );
        }

        var digest = validation.SourceSha256
            ?? throw new InvalidOperationException("The successful validation did not provide a source digest.");

        var validated = plan.WithValidation(validation.Diagnostics.RowCount, digest);
        session.SetValidatedPlan(validated, now);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (OptimisticConcurrencyException)
        {
            return new XlsxImportSessionValidationResult.Conflict();
        }

        return new XlsxImportSessionValidationResult.Success(session.Revision, validated, validation.Diagnostics);
    }
}
