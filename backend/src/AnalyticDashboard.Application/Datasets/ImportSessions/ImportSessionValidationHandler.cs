using AnalyticDashboard.Application.Common.Exceptions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Domain.Entities;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Application.Datasets.ImportSessions;

public sealed class ImportSessionValidationHandler
{
    private readonly IImportSessionRepository _repository;
    private readonly ICsvImportValidator _validator;
    private readonly TimeProvider _timeProvider;

    public ImportSessionValidationHandler(
        IImportSessionRepository repository,
        ICsvImportValidator validator,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _validator = validator;
        _timeProvider = timeProvider;
    }

    public async Task<ImportSessionValidationResult> HandleAsync(
        Guid sessionId,
        Guid ownerId,
        long expectedRevision,
        IReadOnlyList<string>? columnTypes,
        CsvRepairOptions? repairOptions,
        IReadOnlyList<CsvManualCorrection>? manualCorrections,
        IReadOnlyList<CsvFragmentCorrection>? fragmentCorrections,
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
            return new ImportSessionValidationResult.NotFound();
        }

        if (session.Status != ImportSessionStatus.Ready
            || !session.SourceFormat.IsDelimitedText()
            || session.Revision != expectedRevision
            || session.Plan is not DelimitedTextImportPlan previewPlan)
        {
            return new ImportSessionValidationResult.Conflict();
        }

        DelimitedTextImportPlan plan;

        try
        {
            plan = previewPlan.WithTypes(columnTypes, dateFormats);
        }
        catch (ArgumentException)
        {
            return new ImportSessionValidationResult.InvalidTypes();
        }

        try
        {
            if (repairOptions is not null)
            {
                plan = plan.WithRepairOptions(repairOptions);
            }
        }
        catch (ArgumentException)
        {
            return new ImportSessionValidationResult.InvalidRepairOptions();
        }

        try
        {
            if (fragmentCorrections is not null)
            {
                plan = plan.WithFragmentCorrections(fragmentCorrections);
            }
        }
        catch (ArgumentException)
        {
            return new ImportSessionValidationResult.InvalidFragmentCorrections();
        }

        try
        {
            if (manualCorrections is not null)
            {
                plan = plan.WithManualCorrections(manualCorrections);
            }
        }
        catch (ArgumentException)
        {
            return new ImportSessionValidationResult.InvalidManualCorrections();
        }

        CsvValidationSummary validation;

        try
        {
            validation = await _validator.ValidateSessionAsync(
                session,
                plan,
                cancellationToken
            );
        }
        catch (OptimisticConcurrencyException)
        {
            return session.IsExpired(_timeProvider.GetUtcNow().UtcDateTime)
                ? new ImportSessionValidationResult.NotFound()
                : new ImportSessionValidationResult.Conflict();
        }
        catch (DelimitedValueValidationException exception)
        {
            return new ImportSessionValidationResult.ValueFailure(
                expectedRevision, exception.Diagnostics, exception.Structure);
        }
        catch (CsvStructuralValidationException exception)
        {
            return new ImportSessionValidationResult.StructuralFailure(
                expectedRevision,
                exception.Diagnostics
            );
        }
        catch (CsvPreviewException exception)
        {
            return new ImportSessionValidationResult.Failed(
                exception.Failure,
                exception.Message,
                exception.Diagnostics
            );
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var validated = plan.WithValidation(
            validation.RowCount,
            validation.RepairSummary,
            validation.ContentSha256
        );

        if (validation.RetainedRevision is { } revision)
        {
            return new ImportSessionValidationResult.Success(revision, validated, validation.Diagnostics);
        }

        if (session.IsExpired(now))
        {
            return new ImportSessionValidationResult.NotFound();
        }

        session.SetValidatedPlan(validated, now);

        try
        {
            await _repository.SaveRevisionAsync(session, expectedRevision, cancellationToken);
        }
        catch (OptimisticConcurrencyException)
        {
            return new ImportSessionValidationResult.Conflict();
        }

        return new ImportSessionValidationResult.Success(
            session.Revision,
            validated,
            validation.Diagnostics
        );
    }
}
